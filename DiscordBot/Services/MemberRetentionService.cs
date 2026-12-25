using System.Net.Http;
using Discord.WebSocket;
using DiscordBot.Settings;

namespace DiscordBot.Services;

/// <summary>
/// Erases the stored data of people who left the server <see cref="MemberDataRetentionSettings.DaysAfterLeaving"/> days ago.
/// Leave events set the date and joins clear it; a daily run (<see cref="MemberExpiry"/>) catches what the bot missed.
/// </summary>
public sealed class MemberRetentionService
{
    private const string ServiceName = nameof(MemberRetentionService);

    private static readonly TimeSpan RunInterval = TimeSpan.FromDays(1);
    /// <summary>After the tables are created and the member list is downloaded.</summary>
    private static readonly TimeSpan FirstRunDelay = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan PauseBetweenLookups = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan LookupTimeout = TimeSpan.FromSeconds(30);

    private readonly DiscordSocketClient _client;
    private readonly GatewayAccess _access;
    private readonly BotSettings _settings;
    private readonly DatabaseService _database;
    private readonly PrivacyService _privacy;
    private readonly ILoggingService _logging;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly CancellationToken _shutdownToken;

    public MemberRetentionService(DiscordSocketClient client, GatewayAccess access, BotSettings settings, DatabaseService database,
        PrivacyService privacy, ILoggingService logging, IHttpClientFactory httpClientFactory, CancellationTokenSource cts)
    {
        _client = client;
        _access = access;
        _settings = settings;
        _database = database;
        _privacy = privacy;
        _logging = logging;
        _httpClientFactory = httpClientFactory;
        _shutdownToken = cts.Token;

        if (!settings.MemberDataRetention.Enabled)
            return;

        if (access.GuildMembers)
        {
            // Also raised for kicks and bans. Not awaited: the queries must not hold up the gateway.
            client.UserLeft += (guild, user) =>
            {
                if (guild.Id == settings.GuildId)
                    OnLeftAsync(user.Id).SafeFireAndForget(ServiceName);
                return Task.CompletedTask;
            };
            client.UserJoined += user =>
            {
                if (user.Guild.Id == settings.GuildId)
                    OnJoinedAsync(user.Id).SafeFireAndForget(ServiceName);
                return Task.CompletedTask;
            };
        }
        Task.Run(RunLoop).SafeFireAndForget(ServiceName);
    }

    internal Task OnLeftAsync(ulong userId) =>
        _database.MemberDataQuery.RecordDeparture(userId.ToString(), DateTime.UtcNow, _privacy.IdsOutsideDatabase().Contains(userId));

    internal Task OnJoinedAsync(ulong userId) => _database.MemberDataQuery.ClearDepartures(userId.ToString());

    private async Task RunLoop()
    {
        await Task.Delay(FirstRunDelay, _shutdownToken);

        var retention = _settings.MemberDataRetention;
        using var http = _httpClientFactory.CreateClient();
        http.Timeout = LookupTimeout;
        var members = new GuildMembershipSource(http, _settings.Token, _settings.GuildId,
            () => GuildMembershipSource.GatewayMemberList(_client, _access, _settings.GuildId));

        using var timer = new PeriodicTimer(RunInterval);
        do
        {
            try
            {
                var expiry = new MemberExpiry(_database.MemberDataQuery, members, _privacy.IdsOutsideDatabase, _privacy.EraseAsync,
                    TimeSpan.FromDays(retention.DaysAfterLeaving), retention.MaxChecksPerRun, retention.DryRun, PauseBetweenLookups, TimeProvider.System);
                var result = await expiry.RunAsync(_shutdownToken);
                await _logging.Log(LogBehaviour.Console | LogBehaviour.File, $"[{ServiceName}] {Line(result, retention)}",
                    result.Failed > 0 ? ExtendedLogSeverity.Warning : ExtendedLogSeverity.Info);
            }
            catch (Exception e) when (!_shutdownToken.IsCancellationRequested)
            {
                LoggingService.LogToConsole($"[{ServiceName}] Run failed: {e}", ExtendedLogSeverity.Error);
            }
        } while (await timer.WaitForNextTickAsync(_shutdownToken));
    }

    /// <summary><c>Erased the data of 3 of 3 people who left over 30 days ago. 2 newly found to have left, 1 came back.</c> Counts only, never who.</summary>
    internal static string Line(ExpiryResult result, MemberDataRetentionSettings settings)
    {
        var line = settings.DryRun
            ? $"Dry run, nothing erased: {result.Due} people left over {settings.DaysAfterLeaving} days ago."
            : $"Erased the data of {result.Erased} of {result.Due} people who left over {settings.DaysAfterLeaving} days ago.";
        line += $" {result.Marked} newly found to have left, {result.Returned} came back.";
        if (result.LookedUp is { } n)
            line += $" No complete member list: looked up {n} people one at a time.";
        if (result.Failed > 0)
            line += $" {result.Failed} could not be checked or erased.";
        if (result.StoppedEarly)
            line += " Stopped early after too many failures in a row.";
        return line;
    }
}
