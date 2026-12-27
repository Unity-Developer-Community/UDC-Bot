using System.IO;
using System.Net.Http;
using Discord.Net;
using Discord.WebSocket;
using DiscordBot.Settings;

namespace DiscordBot.Services.Moderation;

/// <summary>
/// Catches the common scam wave: the same account posting messages that are all images across
/// several channels in quick succession (rules in <see cref="ImageSpamThresholds"/>). Messages below
/// the thresholds are only remembered; the one that crosses one deletes every remembered message,
/// times the member out, posts a report to the log channel and an alert card with the member's earlier
/// messages and moderator buttons in the AutoMod channel (<see cref="ImageSpamAlertService"/>).
/// </summary>
public class ImageSpamGuardService
{
    private const string ServiceName = "ImageSpamGuard";
    private const string AuditLogReason = "Malicious activity detected";
    private const int QuietFetchLimit = 20;
    private static readonly TimeSpan QuietFetchTimeout = TimeSpan.FromSeconds(5);

    private readonly DiscordSocketClient _client;
    private readonly ILoggingService _loggingService;
    private readonly BotDeletionRegistry _deletionRegistry;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ImageSpamGuardSettings _guardSettings;
    private readonly ImageSpamEditSettings _editSettings;
    private readonly ImageSpamVoiceSettings _voiceSettings;
    private readonly ulong _moderatorRoleId;
    private readonly ImageSpamAlertService _alerts;
    private readonly ImageSpamTracker _tracker;

    public ImageSpamGuardService(DiscordSocketClient client, BotSettings settings, ILoggingService loggingService,
        BotDeletionRegistry deletionRegistry, IHttpClientFactory httpClientFactory, ImageSpamAlertService alerts,
        GatewayAccess gatewayAccess)
    {
        _client = client;
        _loggingService = loggingService;
        _deletionRegistry = deletionRegistry;
        _httpClientFactory = httpClientFactory;
        _alerts = alerts;
        _guardSettings = settings.ImageSpamGuard;
        _editSettings = _guardSettings.EditedImages ?? new ImageSpamEditSettings();
        _voiceSettings = _guardSettings.VoiceChannels ?? new ImageSpamVoiceSettings();
        _moderatorRoleId = settings.Roles.Moderator;
        _tracker = new ImageSpamTracker(TimeSpan.FromMinutes(Math.Max(1, _guardSettings.WindowMinutes)), ImageSpamThresholds.From(_guardSettings));

        if (!_guardSettings.Enabled)
        {
            LoggingService.LogToConsole($"[{ServiceName}] Disabled in settings.", ExtendedLogSeverity.Info);
            return;
        }

        if (!gatewayAccess.MessageContent)
        {
            // Attachments arrive empty, so no message would ever count as an image post.
            LoggingService.LogToConsole($"[{ServiceName}] Not running: the bot doesn't have the Message Content intent.", ExtendedLogSeverity.Warning);
            return;
        }

        if ((settings.Channels.AutoMod?.Id ?? 0) == 0)
            LoggingService.LogToConsole($"[{ServiceName}] Channels.AutoMod is not configured: no alerts will be posted to AutoMod.",
                ExtendedLogSeverity.Warning);

        client.MessageReceived += EventGuard.Guarded<SocketMessage>(MessageReceived, nameof(MessageReceived));
        if (_editSettings.Enabled)
            client.MessageUpdated += EventGuard.Guarded<Cacheable<IMessage, ulong>, SocketMessage, ISocketMessageChannel>(MessageUpdated, nameof(MessageUpdated));
    }

    private Task MessageReceived(SocketMessage message)
    {
        if (message is not SocketUserMessage userMessage || message.Author.IsUserBotOrWebhook())
            return Task.CompletedTask;
        if (message.Channel is not SocketGuildChannel || message.Author is not SocketGuildUser member || IsExempt(member))
            return Task.CompletedTask;

        var forwarded = userMessage.ForwardedMessages?.Select(f => f.Message).FirstOrDefault(m => m != null);
        var attachments = userMessage.Attachments.Count > 0 || forwarded == null ? userMessage.Attachments : forwarded.Attachments;
        var shapes = attachments.Select(a => new AttachmentShape(a.Filename, a.ContentType)).ToList();
        var imageCount = ImageSpamShape.ImageCount(shapes, null);
        if (imageCount < 1)
            return Task.CompletedTask;

        var text = string.IsNullOrWhiteSpace(message.Content) ? forwarded?.Content ?? string.Empty : message.Content;
        var hit = new ImageSpamHit(message.Channel.Id, message.Id, DateTimeOffset.UtcNow, text, shapes.Select(s => s.Filename).ToList(), imageCount);
        Dispatch(member, userMessage, hit, attachments, ImageSpamEditKind.None, null);
        return Task.CompletedTask;
    }

    /// <summary>
    /// An edit that adds images counts like a new image post, and triggers at once when it is the quick edit of a short message.
    /// Uses only Discord.Net's cached copy from before the edit: downloading it would return the edited message, so an
    /// uncached one (posted before a restart) is ignored.
    /// </summary>
    private Task MessageUpdated(Cacheable<IMessage, ulong> before, SocketMessage after, ISocketMessageChannel channel)
    {
        if (!before.HasValue || after is not SocketUserMessage afterMessage || after.Author.IsUserBotOrWebhook())
            return Task.CompletedTask;
        if (after.Channel is not SocketGuildChannel || after.Author is not SocketGuildUser member || IsExempt(member))
            return Task.CompletedTask;

        var previous = before.Value;
        var kind = ImageSpamEdit.Classify(
            StateOf(previous.Attachments, previous.Content), StateOf(after.Attachments, after.Content),
            after.Timestamp, after.EditedTimestamp, _editSettings);
        if (kind == ImageSpamEditKind.None)
            return Task.CompletedTask;

        var shapes = after.Attachments.Select(a => new AttachmentShape(a.Filename, a.ContentType)).ToList();
        var hit = new ImageSpamHit(after.Channel.Id, after.Id, DateTimeOffset.UtcNow, after.Content ?? string.Empty,
            shapes.Select(s => s.Filename).ToList(), ImageSpamShape.ImageCount(shapes, null), AddedByEdit: true);
        // Classify returned a kind, so the message has an edit timestamp.
        var editDelay = (after.EditedTimestamp ?? after.Timestamp) - after.Timestamp;
        Dispatch(member, afterMessage, hit, after.Attachments, kind, editDelay);
        return Task.CompletedTask;
    }

    private static ImageSpamMessageState StateOf(IReadOnlyCollection<IAttachment> attachments, string? content) =>
        new(attachments.Select(a => a.Id).ToList(), attachments.Select(a => new AttachmentShape(a.Filename, a.ContentType)).ToList(), content ?? string.Empty);

    /// <summary>
    /// Picks how a counted image message is handled: the quick-edit rule and the voice chat rules trigger at once, everything
    /// else is counted by the normal rules. The hit is recorded exactly once on every path.
    /// </summary>
    /// <param name="editDelay">Edited minus posted time for an edit, or null for a new post.</param>
    private void Dispatch(SocketGuildUser member, SocketUserMessage message, ImageSpamHit hit, IReadOnlyCollection<IAttachment> attachments,
        ImageSpamEditKind edit, TimeSpan? editDelay)
    {
        if (edit == ImageSpamEditKind.QuickEdit)
        {
            Track(member, hit, attachments, new ImageSpamRule(ImageSpamRuleKind.QuickEdit, 0, 0, _editSettings.QuickEditSeconds));
            return;
        }

        if (message.Channel is SocketVoiceChannel voiceChannel)
        {
            var humansConnected = voiceChannel.ConnectedUsers.Any(u => !u.IsBot);
            switch (ImageSpamVoice.Decide(editDelay, humansConnected, _voiceSettings, _editSettings))
            {
                case ImageSpamVoiceStep.QuickEdit:
                    var seconds = humansConnected ? _voiceSettings.ConnectedQuickEditSeconds : _editSettings.QuickEditSeconds;
                    Track(member, hit, attachments, new ImageSpamRule(ImageSpamRuleKind.VoiceQuickEdit, 0, 0, seconds));
                    return;
                case ImageSpamVoiceStep.CheckQuiet:
                    // The history fetch is a REST call: keep it off the gateway handler.
                    TrackAfterQuietCheck(member, voiceChannel, message, hit, attachments).SafeFireAndForget(ServiceName);
                    return;
            }
        }

        Track(member, hit, attachments, null);
    }

    private async Task TrackAfterQuietCheck(SocketGuildUser member, SocketVoiceChannel channel, SocketUserMessage message, ImageSpamHit hit,
        IReadOnlyCollection<IAttachment> attachments)
    {
        var quiet = await IsChatQuiet(channel, message, member.Id);
        var rule = quiet ? new ImageSpamRule(ImageSpamRuleKind.VoiceEmptyQuiet, 0, 0) : null;
        Track(member, hit, attachments, rule);
    }

    /// <summary>Whether nobody else talked in the chat before the message. A failed or slow fetch counts as not quiet.</summary>
    private async Task<bool> IsChatQuiet(SocketVoiceChannel channel, SocketUserMessage message, ulong posterId)
    {
        try
        {
            using var cts = new CancellationTokenSource(QuietFetchTimeout);
            var earlier = await ((IMessageChannel)channel).GetMessagesAsync(message.Id, Direction.Before, QuietFetchLimit, CacheMode.AllowDownload,
                new RequestOptions { CancelToken = cts.Token }).FlattenAsync();
            var rows = earlier.Select(m => new ImageSpamChatMessage(m.Author.Id, m.Author.IsUserBotOrWebhook(), m.Timestamp)).ToList();
            return ImageSpamVoice.IsQuiet(rows, posterId, message.Timestamp, _voiceSettings.QuietMinutes);
        }
        catch (Exception e) when (e is HttpException or OperationCanceledException or TimeoutException)
        {
            LoggingService.LogToConsole($"[{ServiceName}] Quiet check for voice channel {channel.Id} failed ({e.GetType().Name}): counting it as not quiet.",
                ExtendedLogSeverity.Warning);
            return false;
        }
    }

    private void Track(SocketGuildUser member, ImageSpamHit hit, IReadOnlyCollection<IAttachment> attachments, ImageSpamRule? immediateRule)
    {
        var result = immediateRule != null ? _tracker.Trigger(member.Id, hit, immediateRule) : _tracker.Record(member.Id, hit);

        switch (result.Outcome)
        {
            case ImageSpamOutcome.Triggered:
                ActOnSpam(member, attachments, result.Hits, result.Rule?.Description ?? "image spam").SafeFireAndForget(ServiceName);
                break;
            case ImageSpamOutcome.AlreadyActioned:
                DeleteHits(result.Hits).SafeFireAndForget(ServiceName);
                break;
        }
    }

    private bool IsExempt(SocketGuildUser member) =>
        member.GuildPermissions.Administrator
        || member.GuildPermissions.ManageMessages
        || (_moderatorRoleId != 0 && member.Roles.Any(r => r.Id == _moderatorRoleId));

    private async Task ActOnSpam(SocketGuildUser member, IReadOnlyCollection<IAttachment> lastAttachments, IReadOnlyList<ImageSpamHit> hits, string ruleDescription)
    {
        // Started first and awaited when the alert is posted, so it runs alongside the timeout and the deletes. Not
        // started without an AutoMod channel: no alert is posted then, and the search would be wasted requests.
        var history = _alerts.PostsAlerts
            ? _alerts.LookupHistory(member, hits)
            : Task.FromResult(HistorySearch.Unavailable("no AutoMod channel"));
        var timeoutResult = await TryTimeout(member);
        // Copy the image before deleting, since its link stops working once the message is gone.
        var (copy, copyNote) = await CopyOneImage(lastAttachments);
        List<FileAttachment> files = copy is { } copied ? [copied] : [];
        // The copy holds the image bytes in memory: release it however the rest goes.
        try
        {
            var (deleted, failures) = await DeleteHits(hits);

            LoggingService.LogToConsole(
                $"[{ServiceName}] Triggered for {member.GetUserLoggingString()}: deleted {deleted}/{hits.Count}, timeout: {timeoutResult}",
                ExtendedLogSeverity.Warning);

            var report = new AuditLogCards.ImageSpamReport(
                CardUser.From(member),
                ruleDescription,
                _guardSettings.WindowMinutes,
                hits.Select(h => new AuditLogCards.SpamMessage(h.ChannelId, h.MessageId, h.Text, h.FileNames, h.AddedByEdit)).ToList(),
                deleted,
                failures,
                timeoutResult,
                files.Select(f => $"attachment://{f.FileName}").ToList(),
                copyNote,
                _alerts.PostsAlerts);

            IUserMessage? reportMessage;
            try
            {
                reportMessage = await _loggingService.LogComponentsToChannel(AuditLogCards.ImageSpamReportCard(report, DateTimeOffset.UtcNow), files, LogTopic.Moderation);
            }
            catch (HttpException e) when (files.Count > 0)
            {
                // Most likely the upload was too large: send the report without the image.
                report = report with { CopiedImageUrls = [], CopyNote = $"Couldn't upload the copied image ({e.HttpCode})." };
                reportMessage = await _loggingService.LogComponentsToChannel(AuditLogCards.ImageSpamReportCard(report, DateTimeOffset.UtcNow), topic: LogTopic.Moderation);
            }

            await _alerts.PostAlert(member, ruleDescription, hits.Count, _guardSettings.WindowMinutes, timeoutResult, reportMessage, history);
        }
        finally
        {
            foreach (var file in files)
                file.Dispose();
        }
    }

    private async Task<string> TryTimeout(SocketGuildUser member)
    {
        var self = member.Guild.CurrentUser;
        if (!self.GuildPermissions.ModerateMembers)
            return "❌ not timed out: the bot is missing the Moderate Members permission";
        if (member.Hierarchy >= self.Hierarchy)
            return "❌ not timed out: the member's top role is not below the bot's";

        var duration = TimeSpan.FromHours(Math.Clamp(_guardSettings.TimeoutHours, 1, ImageSpamGuardSettings.MaxTimeoutHours));
        try
        {
            await member.SetTimeOutAsync(duration, new RequestOptions { AuditLogReason = AuditLogReason });
            return $"✅ {duration.TotalHours:0} hours, until {AuditLogCards.Timestamp(DateTimeOffset.UtcNow + duration)}";
        }
        catch (HttpException e)
        {
            return $"❌ not timed out: Discord returned {(int)e.HttpCode} {e.Reason}".TrimEnd();
        }
    }

    private async Task<(FileAttachment? File, string? Note)> CopyOneImage(IReadOnlyCollection<IAttachment> attachments)
    {
        const string failed = "Couldn't copy an image (too large, unsupported or no longer available).";
        var list = attachments.ToList();
        if (ImageSpamThumbnail.PickIndex(list.Select(a => (long)a.Size).ToList(), Random.Shared) is not { } index)
            return (null, failed);

        byte[]? bytes;
        using (var http = _httpClientFactory.CreateClient())
        {
            http.Timeout = TimeSpan.FromSeconds(15);
            // Attachment.Size is what Discord reported: cap what is actually read too.
            http.MaxResponseContentBufferSize = ImageSpamThumbnail.MaxSourceBytes;
            bytes = await TryDownload(http, list[index].Url);
        }
        if (bytes == null)
            return (null, failed);

        // Production has half a CPU: keep the decode off the gateway thread.
        var thumbnail = await Task.Run(() => ImageSpamThumbnail.TryCreate(bytes));
        if (thumbnail == null)
            return (null, failed);

        var note = list.Count > 1 ? $"Showing 1 of {list.Count} images, picked at random and resized." : null;
        // FileAttachment.Dispose disposes the stream; ActOnSpam disposes it.
        return (new FileAttachment(new MemoryStream(thumbnail), "spam.jpg"), note);
    }

    private static async Task<byte[]?> TryDownload(HttpClient http, string url)
    {
        try
        {
            return await http.GetByteArrayAsync(url);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }

    private async Task<(int Deleted, List<string> Failures)> DeleteHits(IReadOnlyList<ImageSpamHit> hits)
    {
        // Register first: the gateway delete event can arrive before the REST call returns.
        _deletionRegistry.Register(hits.Select(h => h.MessageId), DateTimeOffset.UtcNow);

        var deleted = 0;
        var failures = new List<string>();
        foreach (var hit in hits)
        {
            if (_client.GetChannel(hit.ChannelId) is not IMessageChannel channel)
            {
                failures.Add($"<#{hit.ChannelId}> not found");
                continue;
            }
            try
            {
                await channel.DeleteMessageAsync(hit.MessageId, new RequestOptions { AuditLogReason = AuditLogReason });
                deleted++;
            }
            catch (HttpException e) when (e.DiscordCode == DiscordErrorCode.UnknownMessage)
            {
                // Already deleted by the author or a moderator.
                deleted++;
            }
            catch (HttpException e)
            {
                failures.Add($"<#{hit.ChannelId}>: {(int)e.HttpCode}");
            }
            catch (TimeoutException)
            {
                // Also Discord.Net's rate limit error, likely while a temporary channel's old messages are being deleted.
                failures.Add($"<#{hit.ChannelId}>: timed out or rate limited");
            }
        }
        return (deleted, failures);
    }
}
