using System.Net;
using Discord.Net;
using Discord.Rest;
using Discord.WebSocket;
using DiscordBot.Services.Moderation;
using DiscordBot.Settings;

namespace DiscordBot.Services.Logging;

/// <summary>
/// Every hour, removes old entries from the log files (<see cref="LogFiles"/>, always) and the bot's own old messages from
/// its log channels and the AutoMod channel (<see cref="LogSweeper"/>, when <see cref="LogRetentionSettings.Enabled"/>).
/// </summary>
public sealed class LogRetentionService
{
    private const string ServiceName = nameof(LogRetentionService);

    private static readonly TimeSpan SweepInterval = TimeSpan.FromHours(1);
    private static readonly TimeSpan FirstSweepDelay = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan PauseBetweenDeletes = TimeSpan.FromSeconds(1);

    private readonly DiscordSocketClient _client;
    private readonly LogRetentionSettings _settings;
    private readonly ChannelSettings _channels;
    private readonly ILoggingService _logging;
    private readonly BotDeletionRegistry _botDeletions;
    private readonly LogFiles _files;
    private readonly CancellationToken _shutdownToken;

    public LogRetentionService(DiscordSocketClient client, BotSettings settings, ILoggingService logging, BotDeletionRegistry botDeletions,
        LogFiles files, CancellationTokenSource cts)
    {
        _client = client;
        _settings = settings.LogRetention;
        _channels = settings.Channels;
        _logging = logging;
        _botDeletions = botDeletions;
        _files = files;
        _shutdownToken = cts.Token;

        // Two loops: a long sweep must not delay the files.
        Task.Run(CleanFilesLoop).SafeFireAndForget(ServiceName);
        if (_settings.Enabled)
            Task.Run(SweepLoop).SafeFireAndForget(ServiceName);
    }

    private async Task CleanFilesLoop()
    {
        using var timer = new PeriodicTimer(LogFiles.CleanUpInterval);
        do
        {
            try { _files.CleanUp(); }
            catch (Exception e) { LoggingService.LogToConsole($"[{ServiceName}] Couldn't clean up the log files: {e.Message}", ExtendedLogSeverity.Error); }
        } while (await timer.WaitForNextTickAsync(_shutdownToken));
    }

    private async Task SweepLoop()
    {
        await Task.Delay(FirstSweepDelay, _shutdownToken);
        var sweeper = new LogSweeper(
            LogChannels.SweptChannels(_channels).Select(c => new DiscordSweepChannel(_client, c.Id, c.Name)),
            _client.CurrentUser.Id, _botDeletions, TimeSpan.FromDays(_settings.Days), _settings.MaxDeletesPerRun, _settings.DryRun,
            PauseBetweenDeletes, TimeProvider.System);

        using var timer = new PeriodicTimer(SweepInterval);
        do
        {
            try
            {
                var results = await sweeper.RunAsync(_shutdownToken);
                // Not to a channel: that would add a log message every hour.
                await _logging.Log(LogBehaviour.Console | LogBehaviour.File, $"[{ServiceName}] {Line(results, _settings)}",
                    results.Any(r => r.Error != null || r.Failed > 0) ? ExtendedLogSeverity.Warning : ExtendedLogSeverity.Info);
            }
            catch (Exception e) when (!_shutdownToken.IsCancellationRequested)
            {
                LoggingService.LogToConsole($"[{ServiceName}] Sweep failed: {e}", ExtendedLogSeverity.Error);
            }
        } while (await timer.WaitForNextTickAsync(_shutdownToken));
    }

    /// <summary><c>Deleted 12 log messages older than 30 days (BotAnnouncement 10, AutoMod 2). More are waiting for the next run.</c></summary>
    internal static string Line(IReadOnlyList<SweepChannelResult> results, LogRetentionSettings settings)
    {
        var total = results.Sum(r => r.Count);
        var line = settings.DryRun
            ? $"Dry run, nothing deleted: found {total} log messages older than {settings.Days} days"
            : $"Deleted {total} log messages older than {settings.Days} days";
        if (total > 0)
            line += $" ({string.Join(", ", results.Where(r => r.Count > 0).Select(r => $"{r.Name} {r.Count}"))})";
        line += ".";
        if (settings.DryRun && total > settings.MaxDeletesPerRun)
            line += $" At most {settings.MaxDeletesPerRun} would go per run.";
        if (results.Any(r => r.MoreWaiting))
            line += " More are waiting for the next run.";
        foreach (var r in results.Where(r => r.Error != null || r.Failed > 0))
            line += r.Error != null ? $" {r.Name} stopped early: {r.Error}." : $" {r.Name}: {r.Failed} could not be deleted.";
        return line;
    }

    /// <summary>
    /// Reads and deletes over REST. The gateway's cached channel isn't used: its message cache can have gaps after a
    /// reconnect, and a skipped message would never be looked at again.
    /// </summary>
    private sealed class DiscordSweepChannel(DiscordSocketClient client, ulong channelId, string name) : ISweepChannel
    {
        private const int PageSize = 100;

        public string Name => name;

        // Long enough to wait for Discord's rate limit on old messages, shorter than BotDeletionRegistry.Lifetime.
        private static RequestOptions Options(CancellationToken cancel) =>
            new() { Timeout = (int)TimeSpan.FromMinutes(2).TotalMilliseconds, CancelToken = cancel };

        private IRestMessageChannel? _channel;

        private async Task<IRestMessageChannel> ChannelAsync(CancellationToken cancel) =>
            _channel ??= await client.Rest.GetChannelAsync(channelId, Options(cancel)) as IRestMessageChannel
                ?? throw new InvalidOperationException($"channel {channelId} not found, or it has no messages");

        public async Task<IReadOnlyCollection<SweepMessage>> ReadBeforeAsync(ulong beforeId, CancellationToken cancel)
        {
            var channel = await ChannelAsync(cancel);
            var messages = await channel.GetMessagesAsync(beforeId, Direction.Before, PageSize, Options(cancel)).FlattenAsync();
            return messages.Select(m => new SweepMessage(m.Id, m.Author.Id, m.IsPinned)).ToList();
        }

        public async Task DeleteAsync(ulong messageId, CancellationToken cancel)
        {
            var channel = await ChannelAsync(cancel);
            try
            {
                await channel.DeleteMessageAsync(messageId, Options(cancel));
            }
            catch (HttpException e) when (e.HttpCode == HttpStatusCode.NotFound)
            {
                // Already deleted.
            }
        }
    }
}
