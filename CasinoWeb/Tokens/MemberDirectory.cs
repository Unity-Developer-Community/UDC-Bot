using DiscordBot.Domain;
using DiscordBot.Extensions;
using DiscordBot.Services;
using DiscordBot.Services.Logging;
using Npgsql;

namespace CasinoWeb.Tokens;

/// <summary>A casino account with a name: a member still in the guild.</summary>
public sealed record MemberMatch(string UserId, string Name);

/// <summary>
/// The member names the bot keeps on the casino accounts (<c>CasinoMemberSyncService</c>). The casino has no bot token, so
/// this is the only way it can name anyone but the logged-in member. An account without a name is unknown or no longer in the
/// guild, and is never listed. While the bot has not added the name column yet (the casino deployed first) every name is
/// unknown, the pages use their fallback wording, and one warning says so.
/// </summary>
public sealed class MemberDirectory(ICasinoDatabase database, ILoggingService logging)
{
    public const int MinSearchLength = 2;
    public const int MaxSearchLength = 32;
    public const int MaxResults = 10;

    // Set once the missing column was reported, cleared by the next read that works: one warning per outage, not one per request.
    private int _reportedMissingColumn;

    /// <summary>
    /// Up to <see cref="MaxResults"/> members whose name contains <paramref name="text"/>, names starting with it first, then
    /// alphabetical; never <paramref name="exceptUserId"/>. Nothing for a text outside 2 to 32 characters.
    /// </summary>
    public async Task<IReadOnlyList<MemberMatch>> SearchAsync(ulong exceptUserId, string? text)
    {
        var trimmed = text?.Trim();
        if (trimmed is null || trimmed.Length is < MinSearchLength or > MaxSearchLength)
            return [];

        var rows = await ReadAsync(repo => repo.SearchCasinoUsersByName(trimmed, exceptUserId.ToString(), MaxResults));
        return [.. rows.Select(row => new MemberMatch(row.UserID, row.DisplayName!))];
    }

    /// <summary>The names of the members among <paramref name="userIds"/> who have one, by user ID.</summary>
    public async Task<IReadOnlyDictionary<string, string>> NamesAsync(IEnumerable<string> userIds)
    {
        string[] ids = [.. userIds.Distinct()];
        if (ids.Length == 0)
            return new Dictionary<string, string>();

        var rows = await ReadAsync(repo => repo.GetNamedCasinoUsers(ids));
        return rows.ToDictionary(row => row.UserID, row => row.DisplayName!);
    }

    private async Task<IReadOnlyList<CasinoUser>> ReadAsync(Func<ICasinoRepo, Task<IList<CasinoUser>>> query)
    {
        try
        {
            var repo = database.CasinoQuery ?? throw new InvalidOperationException("Casino database is not available");
            var rows = await query(repo);
            Volatile.Write(ref _reportedMissingColumn, 0);
            return [.. rows.Where(row => row.DisplayName is not null)];
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UndefinedColumn)
        {
            if (Interlocked.Exchange(ref _reportedMissingColumn, 1) == 0)
            {
                await logging.LogChannelAndFile(
                    "MemberDirectory: the casino accounts have no DisplayName column yet, so no member can be named or found until the bot has started with this version.",
                    ExtendedLogSeverity.Warning);
            }
            return [];
        }
    }
}
