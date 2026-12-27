using System.Collections.Concurrent;
using Discord.Net;
using Discord.Rest;
using Discord.WebSocket;
using DiscordBot.Services.Moderation;
using DiscordBot.Settings;

namespace DiscordBot.Services.Server;

public class AuditLogService
{
    private readonly ILoggingService _loggingService;
    private readonly DiscordSocketClient _client;
    private readonly BotSettings _settings;
    private readonly BotDeletionRegistry _botDeletions;

    // Uncached edits already logged (message ID -> edited time), so the unfurl update after an edit isn't logged twice.
    private readonly ConcurrentDictionary<ulong, DateTimeOffset> _uncachedEditsLogged = new();
    private int _auditLogWarned;

    // Another bot's audit-log entry can show up a moment after the delete event.
    private static readonly TimeSpan CleanupAuditDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan CleanupAuditRetryDelay = TimeSpan.FromSeconds(3);
    private readonly BotCleanupDetector _cleanupDetector = new();

    private readonly LogChannels _logChannels;
    private readonly GatewayAccess _gatewayAccess;

    public AuditLogService(DiscordSocketClient client, BotSettings settings, ILoggingService loggingService, BotDeletionRegistry botDeletions, LogChannels logChannels,
        GatewayAccess gatewayAccess)
    {
        _gatewayAccess = gatewayAccess;
        _logChannels = logChannels;
        _botDeletions = botDeletions;
        _loggingService = loggingService;
        _client = client;
        _settings = settings;

        client.MessageDeleted += EventGuard.Guarded<Cacheable<IMessage, ulong>, Cacheable<IMessageChannel, ulong>>(MessageDeleted, nameof(MessageDeleted));
        client.MessagesBulkDeleted += EventGuard.Guarded<IReadOnlyCollection<Cacheable<IMessage, ulong>>, Cacheable<IMessageChannel, ulong>>(MessagesBulkDeleted, nameof(MessagesBulkDeleted));
        // Without content the versions before and after an edit look the same, or like the text was removed.
        if (gatewayAccess.MessageContent)
            client.MessageUpdated += EventGuard.Guarded<Cacheable<IMessage, ulong>, SocketMessage, ISocketMessageChannel>(MessageUpdated, nameof(MessageUpdated));
        client.ThreadDeleted += EventGuard.Guarded<Cacheable<SocketThreadChannel, ulong>>(ThreadDeleted, nameof(ThreadDeleted));
    }

    /// <summary>The bot's own log channels, whose messages are never logged.</summary>
    private bool IsLogChannel(ulong channelId) => _logChannels.IsLogChannel(channelId);

    private async Task MessageDeleted(Cacheable<IMessage, ulong> message, Cacheable<IMessageChannel, ulong> channel)
    {
        // Messages removed by the spam guard are already in its report.
        if (IsLogChannel(channel.Id) || _botDeletions.Contains(message.Id, DateTimeOffset.UtcNow))
            return;

        // Don't download the channel: it may be a thread that was just deleted.
        IChannel? cachedChannel = channel.HasValue ? channel.Value : _client.GetChannel(channel.Id);
        if (!_logChannels.IsPublicChannel(cachedChannel))
            return;

        if (message.HasValue == false)
        {
            await _loggingService.LogComponentsToChannel(
                AuditLogCards.UncachedDeletedMessageCard(message.Id, CardChannel.From(cachedChannel), DateTimeOffset.UtcNow), topic: LogTopic.MessageAudit);
            return;
        }

        var deleted = message.Value;
        if (deleted.Author.IsBot || deleted.Channel is not IGuildChannel guildChannel)
            return;

        var deletedAt = DateTimeOffset.UtcNow;
        var cleanupBot = _settings.AuditLog.EffectiveCommandCleanupBots.FirstOrDefault(b =>
            b.BotId != 0 && !string.IsNullOrWhiteSpace(b.Prefix) && deleted.Content.StartsWith(b.Prefix, StringComparison.OrdinalIgnoreCase));
        if (cleanupBot != null && guildChannel.Guild is SocketGuild guild)
        {
            // The audit-log check waits a few seconds, so don't hold up the gateway.
            LogUnlessBotCleanup(deleted, guildChannel, guild, cleanupBot.BotId, deletedAt).SafeFireAndForget(nameof(MessageDeleted));
            return;
        }

        await LogDeletedMessage(deleted, guildChannel, deletedAt);
    }

    private async Task LogDeletedMessage(IMessage deleted, IGuildChannel guildChannel, DateTimeOffset deletedAt)
    {
        var card = AuditLogCards.DeletedMessageCard(ToDeletedMessage(deleted, guildChannel.Guild), deletedAt);
        await _loggingService.LogComponentsToChannel(card, topic: LogTopic.MessageAudit);
    }

    /// <summary>Posts the deleted-message card unless the audit log shows <paramref name="botId"/> deleted it (its own command clean-up).</summary>
    private async Task LogUnlessBotCleanup(IMessage deleted, IGuildChannel guildChannel, SocketGuild guild, ulong botId, DateTimeOffset deletedAt)
    {
        if (await DeletedByBot(guild, botId, deleted.Author.Id, guildChannel.Id))
            return;
        await LogDeletedMessage(deleted, guildChannel, deletedAt);
    }

    private async Task<bool> DeletedByBot(SocketGuild guild, ulong botId, ulong authorId, ulong channelId)
    {
        // Without View Audit Log the card is posted as before (the thread-delete check warns about the permission).
        if (!guild.CurrentUser.GuildPermissions.ViewAuditLog)
            return false;

        try
        {
            await Task.Delay(CleanupAuditDelay);
            for (var attempt = 0; attempt < 2; attempt++)
            {
                if (attempt > 0)
                    await Task.Delay(CleanupAuditRetryDelay);
                var entries = (await guild.GetAuditLogsAsync(10, userId: botId, actionType: ActionType.MessageDeleted).FlattenAsync())
                    .Where(e => e.Data is MessageDeleteAuditLogData && e.User != null)
                    .Select(e =>
                    {
                        var data = (MessageDeleteAuditLogData)e.Data;
                        return new BotCleanupDetector.Entry(e.Id, e.User.Id, data.Target?.Id ?? 0, data.ChannelId, data.MessageCount, e.CreatedAt);
                    })
                    .ToList();
                if (_cleanupDetector.TryMatch(botId, authorId, channelId, entries, DateTimeOffset.UtcNow))
                    return true;
            }
            return false;
        }
        catch (Exception e)
        {
            // Never lose a card over the audit log: post it as if no bot had deleted the message.
            LoggingService.LogToConsole($"[{nameof(AuditLogService)}] Couldn't check the audit log for a bot clean-up: {e.Message}", LogSeverity.Warning);
            return false;
        }
    }

    private async Task MessagesBulkDeleted(IReadOnlyCollection<Cacheable<IMessage, ulong>> messages, Cacheable<IMessageChannel, ulong> channel)
    {
        if (IsLogChannel(channel.Id))
            return;

        IChannel? cachedChannel = channel.HasValue ? channel.Value : _client.GetChannel(channel.Id);
        if (!_logChannels.IsPublicChannel(cachedChannel))
            return;
        var guild = (cachedChannel as IGuildChannel)?.Guild;

        var now = DateTimeOffset.UtcNow;
        messages = messages.Where(m => !_botDeletions.Contains(m.Id, now)).ToList();
        var cached = messages.Where(m => m.HasValue).Select(m => m.Value).OrderBy(m => m.Timestamp).ToList();
        var uncachedCount = messages.Count - cached.Count;
        var listed = cached
            .Where(m => !m.Author.IsBot)
            .Select(m => new AuditLogCards.BulkDeletedMessage(AuthorCard(m.Author, guild), m.Content, m.Attachments.Count))
            .ToList();
        // Bot messages count towards the total but aren't listed.
        uncachedCount += cached.Count - listed.Count;
        if (listed.Count == 0 && uncachedCount == 0)
            return;

        await _loggingService.LogComponentsToChannel(
            AuditLogCards.BulkDeletedCard(CardChannel.From(cachedChannel), listed, uncachedCount, DateTimeOffset.UtcNow, _gatewayAccess.MessageContent), topic: LogTopic.MessageAudit);
    }

    private CardUser AuthorCard(IUser author, IGuild? guild)
    {
        // Without the member list, someone who isn't cached may still be here.
        if (!_gatewayAccess.GuildMembers)
            return CardUser.From(author);
        // Deletions from people who left or were banned are what scam waves look like, so call it out.
        var inServer = guild is not SocketGuild socketGuild || socketGuild.GetUser(author.Id) != null;
        return CardUser.From(author, inServer ? null : "no longer in the server");
    }

    private AuditLogCards.DeletedMessage ToDeletedMessage(IMessage message, IGuild guild)
    {
        var forwarded = (message as IUserMessage)?.ForwardedMessages?.Select(f => f.Message).FirstOrDefault(m => m != null);
        var attachments = message.Attachments.Count > 0 || forwarded == null ? message.Attachments : forwarded.Attachments;

        string? replyTo = null;
        if (message.Type == MessageType.Reply && message.Reference?.MessageId.IsSpecified == true)
            replyTo = AuditLogCards.JumpUrl(guild.Id, message.Reference.ChannelId, message.Reference.MessageId.Value);

        return new AuditLogCards.DeletedMessage(
            AuthorCard(message.Author, guild),
            CardChannel.From(message.Channel),
            message.Id,
            message.Timestamp,
            message.Content,
            attachments.Select(a => new CardAttachment(a.Filename, a.Size)).ToList(),
            message.Stickers.Select(st => st.Name).ToList(),
            replyTo,
            forwarded?.Content,
            _gatewayAccess.MessageContent);
    }

    private async Task MessageUpdated(Cacheable<IMessage, ulong> before, SocketMessage after, ISocketMessageChannel channel)
    {
        if (after.Author.IsBot || IsLogChannel(channel.Id) || channel is not SocketGuildChannel guildChannel
            || !_logChannels.IsPublicChannel(guildChannel))
            return;

        // Never download "before": that returns the edited message and made unfurls look like edits.
        var beforeVersion = before.HasValue ? MessageVersion.From(before.Value) : null;
        var afterVersion = MessageVersion.From(after);
        var now = DateTimeOffset.UtcNow;
        DateTimeOffset? lastLogged = _uncachedEditsLogged.TryGetValue(after.Id, out var logged) ? logged : null;

        var decision = MessageEditClassifier.Classify(beforeVersion, afterVersion, now, lastLogged);
        if (decision.Kind == EditKind.Ignore)
            return;
        if (decision.Kind == EditKind.EditedUncached)
            RememberUncachedEdit(after.Id, afterVersion.EditedAt!.Value, now);

        var card = AuditLogCards.EditedMessageCard(new AuditLogCards.EditedMessage(
            AuthorCard(after.Author, guildChannel.Guild),
            CardChannel.From(channel),
            after.Id,
            after.GetJumpUrl(),
            after.Timestamp,
            afterVersion.EditedAt!.Value,
            beforeVersion?.Content,
            after.Content,
            decision.Removed,
            decision.Added));
        await _loggingService.LogComponentsToChannel(card, topic: LogTopic.MessageAudit);
    }

    private void RememberUncachedEdit(ulong messageId, DateTimeOffset editedAt, DateTimeOffset now)
    {
        _uncachedEditsLogged[messageId] = editedAt;
        if (_uncachedEditsLogged.Count <= 200)
            return;
        foreach (var entry in _uncachedEditsLogged.Where(e => now - e.Value > MessageEditClassifier.UncachedEditMaxAge).ToList())
            _uncachedEditsLogged.TryRemove(entry.Key, out _);
    }

    private Task ThreadDeleted(Cacheable<SocketThreadChannel, ulong> thread)
    {
        if (_botDeletions.Contains(thread.Id, DateTimeOffset.UtcNow))
            return Task.CompletedTask;
        if (thread.HasValue && !_logChannels.IsPublicChannel(thread.Value))
            return Task.CompletedTask;

        // The audit-log lookup waits a moment, so don't hold up the gateway.
        LogThreadDeletion(thread.Id, thread.HasValue ? thread.Value : null, DateTimeOffset.UtcNow)
            .SafeFireAndForget(nameof(ThreadDeleted));
        return Task.CompletedTask;
    }

    private async Task LogThreadDeletion(ulong threadId, SocketThreadChannel? thread, DateTimeOffset deletedAt)
    {
        var guild = thread?.Guild ?? _client.GetGuild(_settings.GuildId);
        if (guild == null)
            return;

        var (deletedBy, auditData) = await FindThreadDeleteAudit(guild, threadId);

        // Tag IDs are unique, so they also tell us the forum when the thread wasn't cached.
        var tagIds = thread?.AppliedTags ?? auditData?.AppliedTags ?? [];
        var place = DeletedThreadPlace(thread, tagIds, guild.ForumChannels.Select(f => ((IChannel)f, f.Tags.Select(t => t.Id))));
        if (!_logChannels.IsPublicChannel(place))
            return;
        var parent = thread != null ? thread.ParentChannel as SocketGuildChannel : place as SocketForumChannel;
        var forum = parent as SocketForumChannel;
        var tags = forum?.Tags.Where(t => tagIds.Contains(t.Id)).Select(t => t.Name).ToList() ?? [];

        CardUser? owner = null;
        ulong? ownerId = (thread as IThreadChannel)?.OwnerId;
        if (ownerId != null)
        {
            IUser? ownerUser = guild.GetUser(ownerId.Value) ?? (IUser?)_client.GetUser(ownerId.Value);
            if (ownerUser != null)
                owner = AuthorCard(ownerUser, guild);
        }

        // A forum post's first message lives in the thread. A thread started from a message shares
        // that message's ID, but the message lives in the parent channel's cache.
        var starter = thread?.GetCachedMessage(threadId)
                      ?? (thread?.ParentChannel as SocketTextChannel)?.GetCachedMessage(threadId);
        var info = new AuditLogCards.DeletedThread(
            threadId,
            thread?.Name ?? auditData?.ThreadName,
            forum != null,
            parent != null ? CardChannel.From(parent) : null,
            owner,
            ownerId,
            tags,
            thread?.MessageCount,
            starter?.Content,
            starter?.Attachments.Select(a => new CardAttachment(a.Filename, a.Size)).ToList() ?? [],
            deletedBy != null ? CardUser.From(deletedBy) : null,
            thread != null,
            _gatewayAccess.MessageContent);

        await _loggingService.LogComponentsToChannel(AuditLogCards.DeletedThreadCard(info, deletedAt), topic: LogTopic.MessageAudit);
    }

    /// <summary>
    /// The channel that decides whether a deleted thread gets a card: the thread itself when it was cached, else the forum
    /// that has one of its tags. Null, so no card, when neither is known.
    /// </summary>
    internal static IChannel? DeletedThreadPlace(IChannel? cachedThread, IEnumerable<ulong> appliedTags,
        IEnumerable<(IChannel Forum, IEnumerable<ulong> TagIds)> forums) =>
        cachedThread ?? forums.FirstOrDefault(f => f.TagIds.Intersect(appliedTags).Any()).Forum;

    private async Task<(IUser? DeletedBy, ThreadDeleteAuditLogData? Data)> FindThreadDeleteAudit(SocketGuild guild, ulong threadId)
    {
        if (!guild.CurrentUser.GuildPermissions.ViewAuditLog)
        {
            WarnAuditLogOnce("missing the View Audit Log permission");
            return default;
        }

        // The audit-log entry can show up a little after the gateway event.
        await Task.Delay(TimeSpan.FromSeconds(2));
        try
        {
            var entries = await guild.GetAuditLogsAsync(10, actionType: ActionType.ThreadDelete).FlattenAsync();
            var entry = entries.FirstOrDefault(e =>
                e.Data is ThreadDeleteAuditLogData data && data.ThreadId == threadId &&
                DateTimeOffset.UtcNow - e.CreatedAt < TimeSpan.FromSeconds(30));
            return (entry?.User, entry?.Data as ThreadDeleteAuditLogData);
        }
        catch (HttpException e)
        {
            WarnAuditLogOnce($"audit log request failed ({e.HttpCode})");
            return default;
        }
    }

    private void WarnAuditLogOnce(string reason)
    {
        if (Interlocked.Exchange(ref _auditLogWarned, 1) == 0)
            LoggingService.LogToConsole($"[{nameof(AuditLogService)}] Can't show who deleted threads: {reason}", LogSeverity.Warning);
    }
}
