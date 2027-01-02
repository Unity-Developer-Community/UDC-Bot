using System.Collections.Concurrent;
using System.Net;
using Discord.Net;
using Discord.Rest;
using Discord.WebSocket;
using DiscordBot.Services.Logging;
using DiscordBot.Services.Moderation;
using DiscordBot.Settings;

namespace DiscordBot.Services.Server;

/// <summary>
/// Channels that clean up after themselves (<c>/admin temporary</c>). Every hour, deletes messages older than the channel's
/// retention period (<see cref="TemporaryChannelSweeper"/>), or a forum's posts without activity for that long
/// (<see cref="ForumExpiry"/>). Which channels these are is in the database, nothing about their messages is stored.
/// An administrator can also have a channel cleaned at once and completely (<see cref="StartCleaning"/>).
/// It needs neither privileged intent.
/// </summary>
public sealed class TemporaryChannelService
{
    private const string ServiceName = nameof(TemporaryChannelService);

    public const int DefaultChannelHours = 24, MinChannelHours = 1, MaxChannelHours = 60 * 24;
    public const int DefaultForumHours = 28 * 24, MinForumHours = 7 * 24, MaxForumHours = 365 * 24;

    /// <summary>The preview stops counting here, after ten requests.</summary>
    public const int MaxCounted = 1000;

    private static readonly TimeSpan RunInterval = TimeSpan.FromHours(1);
    private static readonly TimeSpan FirstRunDelay = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Pause = TimeSpan.FromSeconds(1);

    // Only the first runs get near these: they spread an old history over several hours.
    private const int MaxSlowDeletesPerRun = 500;
    private const int MaxPostsPerRun = 200;

    // For a clean-up that an administrator started. It has no limit, but works in rounds: each starts at the current cutoff,
    // so messages that expire meanwhile don't wait until an old history is gone.
    private static readonly TimeSpan CleaningPause = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan CleaningRetryPause = TimeSpan.FromMinutes(2);
    private const int MaxPerCleaningRound = 100;
    internal const int MaxStuckRounds = 5;

    private static readonly Color AccentColour = new(0x5865F2);

    private readonly DiscordSocketClient _client;
    private readonly DatabaseService _database;
    private readonly BotDeletionRegistry _botDeletions;
    private readonly LogChannels _logChannels;
    private readonly BotSettings _settings;
    private readonly ILoggingService _logging;
    private readonly CancellationToken _shutdownToken;
    private readonly TemporaryChannelSweeper _sweeper;
    private readonly TemporaryChannelSweeper _cleaningSweeper;
    private readonly ConcurrentDictionary<ulong, ForumExpiry> _forums = [];

    // At most one per channel: the hourly run, or a clean-up that an administrator started.
    private readonly object _runsLock = new();
    private readonly Dictionary<ulong, ChannelRun> _runs = [];

    public TemporaryChannelService(DiscordSocketClient client, DatabaseService database, BotDeletionRegistry botDeletions, LogChannels logChannels,
        BotSettings settings, ILoggingService logging, CancellationTokenSource cts)
    {
        _client = client;
        _database = database;
        _botDeletions = botDeletions;
        _logChannels = logChannels;
        _settings = settings;
        _logging = logging;
        _shutdownToken = cts.Token;
        _sweeper = new TemporaryChannelSweeper(botDeletions, Pause, TimeProvider.System);
        _cleaningSweeper = new TemporaryChannelSweeper(botDeletions, CleaningPause, TimeProvider.System);

        Task.Run(RunLoop).SafeFireAndForget(ServiceName);
    }

    #region Marking

    public async Task<IList<TemporaryChannel>> GetAllAsync() => await _database.TemporaryChannelQuery.GetAll();

    /// <summary>Posts the notice (not in a forum) and marks the channel, or changes its retention. The next hourly run starts deleting.</summary>
    public async Task MarkAsync(SocketGuildChannel channel, int retentionHours)
    {
        var id = channel.Id.ToString();
        var repo = _database.TemporaryChannelQuery;
        var old = await repo.Get(id);

        // Before the row: nothing is deleted in a channel that doesn't say so.
        var notice = channel is SocketTextChannel textChannel ? await PostNoticeAsync(textChannel) : null;
        try
        {
            await repo.Save(id, retentionHours, notice?.Id.ToString() ?? TemporaryChannelProps.NoNotice);
        }
        catch
        {
            if (notice != null)
                await DeleteNoticeAsync(channel, notice.Id.ToString());
            throw;
        }
        CancelRunIn(channel.Id);
        if (old != null)
            await DeleteNoticeAsync(channel, old.NoticeID);
    }

    /// <summary>Stops deleting, at once, and removes the notice. False when the channel wasn't temporary.</summary>
    public async Task<bool> UnmarkAsync(SocketGuildChannel channel)
    {
        var id = channel.Id.ToString();
        var repo = _database.TemporaryChannelQuery;
        if (await repo.Get(id) is not { } row)
            return false;
        await repo.Remove(id);
        CancelRunIn(channel.Id);
        await DeleteNoticeAsync(channel, row.NoticeID);
        return true;
    }

    /// <summary>Why this channel can't be temporary, or null when it can.</summary>
    public string? Refusal(SocketGuildChannel channel)
    {
        if (!IsForum(channel) && channel is not SocketTextChannel or SocketThreadChannel)
            return "Only text, voice, stage and forum channels can be temporary.";
        if (LogChannels.SweptChannels(_settings.Channels).Any(c => c.Id == channel.Id))
            return "That is one of the bot's log channels.";
        if (_logChannels.IsComplaintChannel(channel))
            return "That is a complaint channel.";
        var missing = MissingPermissions(channel);
        return missing.Count > 0 ? $"The bot is missing permissions there: {string.Join(", ", missing)}." : null;
    }

    public static bool IsForum(SocketGuildChannel channel) => channel is SocketForumChannel;

    public static IReadOnlyList<string> MissingPermissions(SocketGuildChannel channel) =>
        MissingPermissions(channel.Guild.CurrentUser.GetPermissions(channel), IsForum(channel), channel is SocketVoiceChannel);

    internal static IReadOnlyList<string> MissingPermissions(ChannelPermissions has, bool forum, bool voice)
    {
        var needed = new List<(bool Has, string Name)>
        {
            (has.ViewChannel, "View Channel"),
            // Without it Discord answers with no messages instead of an error, and every forum post would look inactive.
            (has.ReadMessageHistory, "Read Message History"),
        };
        if (forum)
        {
            needed.Add((has.ManageThreads, "Manage Threads"));
        }
        else
        {
            needed.Add((has.SendMessages, "Send Messages"));
            needed.Add((has.ManageMessages, "Manage Messages"));
        }
        if (voice)
            needed.Add((has.Connect, "Connect"));
        return needed.Where(p => !p.Has).Select(p => p.Name).ToList();
    }

    /// <summary>
    /// How much the first runs would delete, up to <see cref="MaxCounted"/>. For a forum it leaves out posts that Discord
    /// archived recently or not at all: whether those expired takes a request each.
    /// </summary>
    public async Task<int> CountExpiredAsync(SocketGuildChannel channel, int retentionHours)
    {
        var cutoff = DateTimeOffset.UtcNow - TimeSpan.FromHours(retentionHours);
        var count = 0;
        if (channel is SocketForumChannel forum)
        {
            var posts = new DiscordForum(forum);
            for (var before = cutoff; count < MaxCounted;)
            {
                var page = (await posts.ReadArchivedAsync(before, _shutdownToken)).Where(p => p.ArchivedAt < before).ToList();
                if (page.Count == 0)
                    break;
                count += page.Count(p => ForumExpiry.CanExpire(p, cutoff));
                before = page.Min(p => p.ArchivedAt!.Value);
            }
            return count;
        }

        var messages = new DiscordSweepChannel(_client, channel.Id, channel.Name);
        for (var before = SnowflakeUtils.ToSnowflake(cutoff); count < MaxCounted;)
        {
            var page = await messages.ReadBeforeAsync(before, _shutdownToken);
            count += page.Count(m => !m.IsPinned);
            if (page.Count < DiscordSweepChannel.PageSize)
                break;
            before = page.Min(m => m.Id);
        }
        return count;
    }

    #endregion

    #region Texts

    /// <summary>The retention period in hours from the command's options, or why it isn't valid. Neither option means the default.</summary>
    internal static (int Hours, string? Error) ParseRetention(int? hours, int? days, bool forum)
    {
        if (hours == null && days == null)
            return (forum ? DefaultForumHours : DefaultChannelHours, null);

        var total = (hours ?? 0) + (days ?? 0) * 24L;
        var (min, max) = forum ? (MinForumHours, MaxForumHours) : (MinChannelHours, MaxChannelHours);
        return total < min || total > max
            ? (0, $"{(forum ? "Posts in a forum" : "Messages")} can be kept for {DurationText(min)} to {DurationText(max)}.")
            : ((int)total, null);
    }

    /// <summary><c>1 hour</c>, <c>24 hours</c>, <c>28 days</c>, <c>50 hours</c></summary>
    public static string DurationText(int hours) => hours switch
    {
        1 => "1 hour",
        >= 48 when hours % 24 == 0 => $"{hours / 24} days",
        _ => $"{hours} hours",
    };

    /// <summary>For the forum's Post Guidelines, which only the staff edit.</summary>
    public static string GuidelinesText(int retentionHours) =>
        $"Posts with no new replies for {DurationText(retentionHours)} are deleted automatically. Reply to your post to keep it up.";

    /// <summary>Doesn't say how long messages are kept, so nobody can time a message around it.</summary>
    internal static MessageComponent BuildNotice() =>
        new ComponentBuilderV2()
            .WithContainer(new ContainerBuilder()
                .WithAccentColor(AccentColour)
                .WithTextDisplay("### 🧹 Messages here are temporary\n" +
                                 "Older messages in this channel are deleted automatically, so it can look empty. Save what you want to keep."))
            .Build();

    #endregion

    #region Notice

    private async Task<IUserMessage> PostNoticeAsync(SocketTextChannel channel)
    {
        IUserMessage notice = await channel.SendMessageAsync(components: BuildNotice(), allowedMentions: AllowedMentions.None,
            flags: MessageFlags.ComponentsV2);
        try
        {
            await notice.PinAsync();
        }
        catch (Exception e) when (e is HttpException or TimeoutException or NotSupportedException)
        {
            // Nice to have: the notice is kept by its ID. Discord.Net refuses to pin in a voice channel's chat (NotSupportedException).
        }
        return notice;
    }

    private async Task DeleteNoticeAsync(SocketGuildChannel channel, string noticeId)
    {
        if (channel is not SocketTextChannel textChannel || !ulong.TryParse(noticeId, out var id) || id == 0)
            return;
        _botDeletions.Register([id], DateTimeOffset.UtcNow);
        try
        {
            await textChannel.DeleteMessageAsync(id);
        }
        catch (Exception e) when (e is HttpException or TimeoutException)
        {
            // Already gone, or the bot may no longer delete there. It is only a leftover text.
        }
    }

    private async Task RestoreNoticeAsync(SocketTextChannel channel, TemporaryChannel row)
    {
        var notice = await PostNoticeAsync(channel);
        // Changed or removed meanwhile: the new row, if any, has its own notice.
        if (await _database.TemporaryChannelQuery.ReplaceNotice(row.ChannelID, row.NoticeID, notice.Id.ToString()) == null)
            await DeleteNoticeAsync(channel, notice.Id.ToString());
    }

    #endregion

    #region Runs

    private async Task RunLoop()
    {
        await Task.Delay(FirstRunDelay, _shutdownToken);
        using var timer = new PeriodicTimer(RunInterval);
        do
        {
            try
            {
                await RunAsync();
            }
            catch (Exception e) when (!_shutdownToken.IsCancellationRequested)
            {
                await LogAsync($"Run failed: {LoggingService.Describe(e)}", ExtendedLogSeverity.Error);
            }
        } while (await timer.WaitForNextTickAsync(_shutdownToken));
    }

    private async Task RunAsync()
    {
        // Without the guild every channel would look deleted.
        if (_client.GetGuild(_settings.GuildId) is not { IsConnected: true } guild)
            return;

        var budget = new Budget { SlowDeletes = MaxSlowDeletesPerRun, Posts = MaxPostsPerRun };
        foreach (var row in await _database.TemporaryChannelQuery.GetAll())
        {
            var channelId = ulong.Parse(row.ChannelID);
            if (TryBeginHourlyRun(channelId) is not { } run)
                continue; // An administrator's clean-up is working on it.
            try
            {
                // Read again now that a change cancels this: earlier channels can take a while.
                if (await _database.TemporaryChannelQuery.Get(row.ChannelID) is { } current)
                {
                    await CleanAsync(guild, channelId, current, budget, _sweeper,
                        () => _forums.GetOrAdd(channelId, _ => new ForumExpiry(_botDeletions, Pause, TimeProvider.System)), run.Token);
                }
            }
            catch (OperationCanceledException) when (run.Token.IsCancellationRequested && !_shutdownToken.IsCancellationRequested)
            {
                // The command changed or removed it, or started a clean-up. The next run uses what is stored then.
            }
            catch (Exception e) when (!_shutdownToken.IsCancellationRequested)
            {
                await LogAsync($"Channel {channelId} failed: {LoggingService.Describe(e)}", ExtendedLogSeverity.Error);
            }
            finally
            {
                EndRun(channelId, run);
            }
        }
    }

    /// <summary>What is left of the limits per run, shared by all channels.</summary>
    private sealed class Budget
    {
        public int SlowDeletes { get; set; }
        public int Posts { get; set; }
    }

    /// <param name="Progressed">Something was deleted, or a post was found to be still active.</param>
    internal sealed record CleanResult(int Deleted, bool Progressed, bool MoreWaiting, string? Error)
    {
        public static readonly CleanResult Finished = new(0, false, false, null);
        public static CleanResult Failed(string error) => new(0, false, true, error);
    }

    private async Task<CleanResult> CleanAsync(SocketGuild guild, ulong channelId, TemporaryChannel row, Budget budget,
        TemporaryChannelSweeper sweeper, Func<ForumExpiry> expiry, CancellationToken cancel)
    {
        if (guild.GetChannel(channelId) is not { } channel)
        {
            // Null only when Discord says that the channel doesn't exist; anything else throws.
            if (await _client.Rest.GetChannelAsync(channelId, new RequestOptions { CancelToken = cancel }) == null)
            {
                await _database.TemporaryChannelQuery.Remove(row.ChannelID);
                _forums.TryRemove(channelId, out _);
                await LogAsync($"Channel {channelId} no longer exists, so it isn't temporary any more.", ExtendedLogSeverity.Info);
            }
            return CleanResult.Finished;
        }

        if (MissingPermissions(channel) is { Count: > 0 } missing)
        {
            var permissions = string.Join(", ", missing);
            await LogAsync($"Nothing deleted in {channel.Name}: missing {permissions}.", ExtendedLogSeverity.Warning);
            return CleanResult.Failed($"missing {permissions}");
        }

        var retention = TimeSpan.FromHours(row.RetentionHours);
        switch (channel)
        {
            case SocketForumChannel forum:
                var posts = await expiry().RunAsync(new DiscordForum(forum), retention, budget.Posts, cancel);
                budget.Posts -= posts.Checked;
                await LogResultAsync(channel.Name, row.RetentionHours, "posts without activity for", posts.Deleted, posts.Failed, posts.MoreWaiting, posts.Error);
                return new CleanResult(posts.Deleted, posts.Checked > posts.Failed, posts.MoreWaiting, posts.Error);

            case SocketTextChannel text:
                ulong.TryParse(row.NoticeID, out var noticeId);
                var messages = await sweeper.RunAsync(new DiscordSweepChannel(_client, channelId, channel.Name), retention, noticeId, budget.SlowDeletes, cancel);
                budget.SlowDeletes -= messages.SlowDeletes;
                await LogResultAsync(channel.Name, row.RetentionHours, "messages older than", messages.Deleted, messages.Failed, messages.MoreWaiting, messages.Error);
                if (messages.NoticeMissing)
                    await RestoreNoticeAsync(text, row);
                return new CleanResult(messages.Deleted, messages.Deleted > 0, messages.MoreWaiting, messages.Error);

            default:
                return CleanResult.Finished;
        }
    }

    private async Task LogResultAsync(string channel, int retentionHours, string what, int deleted, int failed, bool moreWaiting, string? error)
    {
        if (ResultLine(channel, retentionHours, what, deleted, failed, moreWaiting, error) is { } line)
            await LogAsync(line, failed > 0 || error != null ? ExtendedLogSeverity.Warning : ExtendedLogSeverity.Info);
    }

    /// <summary><c>Deleted 12 messages older than 24 hours in Voice 1. More are waiting for the next run.</c> Null when there is nothing to say.</summary>
    internal static string? ResultLine(string channel, int retentionHours, string what, int deleted, int failed, bool moreWaiting, string? error)
    {
        if (deleted == 0 && failed == 0 && !moreWaiting && error == null)
            return null;
        var line = $"Deleted {deleted} {what} {DurationText(retentionHours)} in {channel}.";
        if (failed > 0)
            line += $" {failed} could not be deleted.";
        if (error != null)
            line += $" Stopped early: {error}";
        else if (moreWaiting)
            line += " More are waiting for the next run.";
        return line;
    }

    // Not to a channel: that would add a log message every hour.
    private Task LogAsync(string line, ExtendedLogSeverity severity) =>
        _logging.Log(LogBehaviour.Console | LogBehaviour.File, $"[{ServiceName}] {line}", severity);

    #endregion

    #region Clean-up by an administrator

    /// <summary>
    /// Cleans a temporary channel in the background until nothing old is left, without the limits per run. Channels are
    /// cleaned side by side, because Discord's limit on deleting old messages counts per channel. A restart ends it.
    /// False when the channel is being cleaned already.
    /// </summary>
    public bool StartCleaning(SocketGuildChannel channel)
    {
        ChannelRun? hourly;
        var run = new ChannelRun(byAdministrator: true, _shutdownToken);
        lock (_runsLock)
        {
            if (_runs.TryGetValue(channel.Id, out hourly) && hourly.ByAdministrator)
            {
                run.Dispose();
                return false;
            }
            hourly?.Cancel();
            _runs[channel.Id] = run;
        }
        Task.Run(() => CleanFullyAsync(channel.Id, channel.Name, run, hourly)).SafeFireAndForget(ServiceName);
        return true;
    }

    /// <summary>Stops the clean-up in a channel, or all of them. The channels stay temporary. Returns how many there were.</summary>
    public int StopCleaning(ulong? channelId)
    {
        lock (_runsLock)
        {
            var runs = _runs.Where(r => r.Value.ByAdministrator && (channelId == null || r.Key == channelId)).Select(r => r.Value).ToList();
            runs.ForEach(r => r.Cancel());
            return runs.Count;
        }
    }

    /// <summary>How much the clean-up in this channel has deleted, or null when there is none.</summary>
    public int? CleaningProgress(ulong channelId)
    {
        lock (_runsLock)
            return _runs.TryGetValue(channelId, out var run) && run.ByAdministrator ? run.Deleted : null;
    }

    private async Task CleanFullyAsync(ulong channelId, string name, ChannelRun run, ChannelRun? hourly)
    {
        try
        {
            if (hourly != null)
                await hourly.Ended;

            // One for all rounds: it remembers which posts are still active.
            var expiry = new ForumExpiry(_botDeletions, CleaningPause, TimeProvider.System);
            var error = await RepeatAsync(() => CleaningRoundAsync(channelId, expiry, run.Token), run.AddDeleted, CleaningRetryPause, run.Token);
            await _logging.LogAction(error == null
                    ? $"[{ServiceName}] Finished cleaning {name}: {run.Deleted:N0} deleted."
                    : $"[{ServiceName}] Gave up cleaning {name} after {run.Deleted:N0} deleted: {error}. The hourly run continues.",
                error == null ? ExtendedLogSeverity.Positive : ExtendedLogSeverity.Warning);
        }
        catch (OperationCanceledException) when (run.Token.IsCancellationRequested)
        {
            if (!_shutdownToken.IsCancellationRequested)
                await _logging.LogAction($"[{ServiceName}] Stopped cleaning {name}: at least {run.Deleted:N0} deleted.");
        }
        finally
        {
            EndRun(channelId, run);
        }
    }

    private async Task<CleanResult> CleaningRoundAsync(ulong channelId, ForumExpiry expiry, CancellationToken cancel)
    {
        if (_client.GetGuild(_settings.GuildId) is not { IsConnected: true } guild)
            return CleanResult.Failed("not connected to Discord");
        if (await _database.TemporaryChannelQuery.Get(channelId.ToString()) is not { } row)
            return CleanResult.Finished;
        var budget = new Budget { SlowDeletes = MaxPerCleaningRound, Posts = MaxPerCleaningRound };
        return await CleanAsync(guild, channelId, row, budget, _cleaningSweeper, () => expiry, cancel);
    }

    /// <summary>
    /// Repeats rounds until nothing is waiting. Errors are tried again after a pause: a long clean-up must survive a short
    /// outage. Returns why it gave up, after <see cref="MaxStuckRounds"/> rounds in a row without progress, or null when finished.
    /// </summary>
    internal static async Task<string?> RepeatAsync(Func<Task<CleanResult>> round, Action<int> deleted, TimeSpan retryPause, CancellationToken cancel)
    {
        var stuck = 0;
        while (true)
        {
            cancel.ThrowIfCancellationRequested();
            CleanResult result;
            try
            {
                result = await round();
            }
            catch (Exception e) when (!cancel.IsCancellationRequested)
            {
                result = CleanResult.Failed(e.GetType().Name);
            }

            deleted(result.Deleted);
            if (result is { MoreWaiting: false, Error: null })
                return null;
            stuck = result.Progressed ? 0 : stuck + 1;
            if (stuck >= MaxStuckRounds)
                return result.Error ?? "what is left can't be deleted";
            if (result.Error != null || !result.Progressed)
                await Task.Delay(retryPause, cancel);
        }
    }

    #endregion

    #region One run per channel

    private sealed class ChannelRun(bool byAdministrator, CancellationToken shutdown) : IDisposable
    {
        private readonly CancellationTokenSource _cts = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
        private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _deleted;

        public bool ByAdministrator => byAdministrator;
        public CancellationToken Token => _cts.Token;
        public Task Ended => _ended.Task;
        public int Deleted => Volatile.Read(ref _deleted);

        public void AddDeleted(int count) => Interlocked.Add(ref _deleted, count);
        public void Cancel() => _cts.Cancel();

        public void Dispose()
        {
            _cts.Dispose();
            _ended.TrySetResult();
        }
    }

    /// <summary>Null when something is working on the channel already.</summary>
    private ChannelRun? TryBeginHourlyRun(ulong channelId)
    {
        lock (_runsLock)
        {
            if (_runs.ContainsKey(channelId))
                return null;
            return _runs[channelId] = new ChannelRun(byAdministrator: false, _shutdownToken);
        }
    }

    private void EndRun(ulong channelId, ChannelRun run)
    {
        lock (_runsLock)
        {
            // Not when a clean-up took the place of the hourly run.
            if (_runs.TryGetValue(channelId, out var current) && current == run)
                _runs.Remove(channelId);
            run.Dispose();
        }
    }

    /// <summary>Stops whatever is working on this channel right now.</summary>
    private void CancelRunIn(ulong channelId)
    {
        lock (_runsLock)
        {
            if (_runs.TryGetValue(channelId, out var run))
                run.Cancel();
        }
    }

    #endregion

    /// <summary>A forum over REST: the gateway only knows the active posts, and not when someone last wrote in them.</summary>
    private sealed class DiscordForum(SocketForumChannel forum) : IExpiringForum
    {
        private const int PageSize = 100;

        private readonly Dictionary<ulong, RestThreadChannel> _threads = [];

        // Shorter than BotDeletionRegistry.Lifetime.
        private static RequestOptions Options(CancellationToken cancel) =>
            new() { Timeout = (int)TimeSpan.FromMinutes(4).TotalMilliseconds, CancelToken = cancel };

        public async Task<IReadOnlyCollection<ForumPost>> ReadActiveAsync(CancellationToken cancel) =>
            (await forum.GetActiveThreadsAsync(Options(cancel))).Select(ToPost).ToList();

        public async Task<IReadOnlyCollection<ForumPost>> ReadArchivedAsync(DateTimeOffset before, CancellationToken cancel) =>
            (await forum.GetPublicArchivedThreadsAsync(PageSize, before, Options(cancel))).Select(ToPost).ToList();

        private ForumPost ToPost(RestThreadChannel thread)
        {
            _threads[thread.Id] = thread;
            return new ForumPost(thread.Id, thread.Flags.HasFlag(ChannelFlags.Pinned), thread.IsArchived ? thread.ArchiveTimestamp : null);
        }

        public async Task<ulong?> NewestMessageIdAsync(ulong postId, CancellationToken cancel) =>
            (await _threads[postId].GetMessagesAsync(1, Options(cancel)).FlattenAsync()).FirstOrDefault()?.Id;

        public async Task DeleteAsync(ulong postId, CancellationToken cancel)
        {
            try
            {
                await _threads[postId].DeleteAsync(Options(cancel));
            }
            catch (HttpException e) when (e.HttpCode == HttpStatusCode.NotFound)
            {
                // Already deleted.
            }
        }
    }
}
