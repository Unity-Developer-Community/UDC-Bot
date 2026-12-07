using DiscordBot.Extensions;
using DiscordBot.Services.Logging;

namespace DiscordBot.Services.Fun.Casino;

/// <summary>
/// Keeps <c>casino_users.DisplayName</c> equal to the member's current display name, <c>null</c> once they left the guild.
/// The web casino has no bot token, so it shows these names (gift recipients, history, leaderboards); the bot is the only
/// writer. A full pass runs at start and every <see cref="DefaultInterval"/>, which also names new accounts and heals missed
/// gateway events; a join, leave or rename updates its row at once.
/// </summary>
public class CasinoMemberSyncService
{
    private const string ServiceName = "CasinoMemberSyncService";

    public static readonly TimeSpan DefaultInterval = TimeSpan.FromMinutes(10);

    private readonly ICasinoDatabase _database;
    private readonly ICasinoMemberSource _members;
    private readonly ILoggingService _logging;
    private int _failedPasses;

    public CasinoMemberSyncService(ICasinoDatabase database, ICasinoMemberSource members, ILoggingService logging,
        CancellationTokenSource shutdown, TimeSpan? interval = null)
    {
        _database = database;
        _members = members;
        _logging = logging;

        _members.MemberChanged += EventGuard.Guarded<string, string?>(SyncMember, nameof(SyncMember));
        RunAsync(interval ?? DefaultInterval, shutdown.Token).SafeFireAndForget(ServiceName);
    }

    private async Task RunAsync(TimeSpan interval, CancellationToken shutdown)
    {
        using var timer = new PeriodicTimer(interval);
        try
        {
            while (!shutdown.IsCancellationRequested)
            {
                await SyncAll();
                if (!await timer.WaitForNextTickAsync(shutdown))
                    break;
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>One row, from a gateway event. An account that does not exist is left alone.</summary>
    public async Task SyncMember(string userId, string? displayName)
    {
        // A leave is emptied under the same rule as in a full pass.
        if (displayName == null && !_members.HasFullMemberList)
            return;

        try
        {
            var repo = _database.CasinoQuery ?? throw new InvalidOperationException("Casino database is not available");
            await repo.SetDisplayName(userId, displayName);
        }
        catch (Exception e)
        {
            await _logging.Log(LogBehaviour.Console | LogBehaviour.File, $"[{ServiceName}] Couldn't set the name of {userId}, the next full pass retries.\n{e.Message}",
                ExtendedLogSeverity.Warning);
        }
    }

    /// <summary>Every account. A name is only written when it differs, and only emptied when the member list is complete.</summary>
    /// <returns>How many names were written.</returns>
    public async Task<int> SyncAll()
    {
        try
        {
            var repo = _database.CasinoQuery ?? throw new InvalidOperationException("Casino database is not available");
            var accounts = await repo.GetCasinoUserNames();
            var mayEmpty = _members.HasFullMemberList;

            var written = 0;
            foreach (var account in accounts)
            {
                var name = _members.GetDisplayName(account.UserID);
                if (name == account.DisplayName || (name == null && !mayEmpty))
                    continue;

                await repo.SetDisplayName(account.UserID, name);
                written++;
            }
            _failedPasses = 0;
            return written;
        }
        catch (Exception e)
        {
            // One failure can be the first pass racing the column's creation at start; the second in a row is a real
            // problem, reported once to the channel moderators watch.
            _failedPasses++;
            var behaviour = _failedPasses == 2 ? LogBehaviour.ConsoleChannelAndFile : LogBehaviour.Console | LogBehaviour.File;
            await _logging.Log(behaviour, $"[{ServiceName}] Couldn't sync the member names, the next pass retries.\n{e.Message}",
                ExtendedLogSeverity.Warning);
            return 0;
        }
    }
}
