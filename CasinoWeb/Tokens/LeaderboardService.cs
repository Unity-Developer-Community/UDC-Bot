using System.Collections.Concurrent;
using System.Globalization;
using DiscordBot.Domain;
using DiscordBot.Services.Fun.Casino;

namespace CasinoWeb.Tokens;

/// <summary>One row of the token leaderboard. <paramref name="Name"/> is Discord's <c>Unknown User</c> for a member who left or has no stored name.</summary>
public sealed record TokenStanding(int Rank, string Name, long Tokens, bool IsYou);

/// <param name="Top">The richest members.</param>
/// <param name="You">The caller's own row when they are outside <paramref name="Top"/>, <c>null</c> otherwise (or without an account).</param>
/// <param name="TotalPlayers">Every account.</param>
public sealed record TokenLeaderboard(IReadOnlyList<TokenStanding> Top, TokenStanding? You, int TotalPlayers);

public sealed record GameStanding(int Rank, string Name, double Score, int TotalGames, int Wins, int Losses, double WinPercentage, long NetProfit, bool IsYou);

/// <param name="Top">The best scores.</param>
/// <param name="You">The caller's own row when they are outside <paramref name="Top"/>, <c>null</c> otherwise (or without a game).</param>
/// <param name="TotalPlayers">Every player with at least one game of the filter.</param>
public sealed record GameLeaderboard(IReadOnlyList<GameStanding> Top, GameStanding? You, int TotalPlayers);

/// <summary>
/// The rankings of <c>/casino tokens leaderboard</c> (top 15 balances) and <c>/casino leaderboard</c> (top 9 scores), from the
/// bot's own <see cref="CasinoService"/> queries. Each full ranking is computed once a minute per filter and cut per request:
/// the game ranking reads every <c>Game</c> transaction there is, which a page opened by many members must not repeat.
/// </summary>
public sealed class LeaderboardService(CasinoService casino, MemberDirectory members, TimeProvider time)
{
    public const int TokenTop = 15;
    public const int GameTop = 9;
    public static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(60);

    /// <summary>Discord's wording for a member without a stored name.</summary>
    public const string UnknownName = "Unknown User";

    private readonly SharedCache<List<CasinoUser>> _tokens = new(time, CacheLifetime);

    // The keys are the allow-listed names, so a caller cannot grow the dictionary.
    private readonly ConcurrentDictionary<string, SharedCache<List<GameLeaderboardEntry>>> _games = new(StringComparer.Ordinal);

    /// <summary>Whether <paramref name="game"/> is a filter the game leaderboard accepts: <c>null</c> (all games) or one of <see cref="LeaderboardGames.Names"/>, exactly.</summary>
    public static bool IsKnownFilter(string? game) => game is null || LeaderboardGames.Names.Contains(game, StringComparer.Ordinal);

    public async Task<TokenLeaderboard> GetTokenLeaderboardAsync(ulong userId)
    {
        var all = await _tokens.GetAsync(() => casino.GetLeaderboard(int.MaxValue));
        var me = userId.ToString(CultureInfo.InvariantCulture);
        var myIndex = all.FindIndex(u => u.UserID == me);

        var top = all.Take(TokenTop).ToList();
        List<CasinoUser> shown = myIndex >= TokenTop ? [.. top, all[myIndex]] : top;
        var names = await members.NamesAsync(shown.Select(u => u.UserID));
        TokenStanding Standing(CasinoUser user, int rank) => new(rank, names.GetValueOrDefault(user.UserID) ?? UnknownName, user.Tokens, user.UserID == me);

        return new TokenLeaderboard(
            [.. top.Select((user, i) => Standing(user, i + 1))],
            myIndex >= TokenTop ? Standing(all[myIndex], myIndex + 1) : null,
            all.Count);
    }

    /// <param name="game"><c>null</c> for every game, else one of <see cref="LeaderboardGames.Names"/>; anything else throws.</param>
    public async Task<GameLeaderboard> GetGameLeaderboardAsync(ulong userId, string? game)
    {
        if (!IsKnownFilter(game))
            throw new ArgumentException($"Unknown leaderboard filter: {game}", nameof(game));

        var cache = _games.GetOrAdd(game ?? string.Empty, _ => new SharedCache<List<GameLeaderboardEntry>>(time, CacheLifetime));
        var all = await cache.GetAsync(async () => (await casino.GetGameLeaderboard(game, int.MaxValue, null)).Entries);
        var me = userId.ToString(CultureInfo.InvariantCulture);
        var myIndex = all.FindIndex(e => e.UserID == me);

        var top = all.Take(GameTop).ToList();
        List<GameLeaderboardEntry> shown = myIndex >= GameTop ? [.. top, all[myIndex]] : top;
        var names = await members.NamesAsync(shown.Select(e => e.UserID));
        GameStanding Standing(GameLeaderboardEntry entry, int rank) => new(
            rank, names.GetValueOrDefault(entry.UserID) ?? UnknownName, entry.Score, entry.TotalGames, entry.Wins, entry.Losses, entry.WinPercentage, entry.NetProfit, entry.UserID == me);

        return new GameLeaderboard(
            [.. top.Select((entry, i) => Standing(entry, i + 1))],
            myIndex >= GameTop ? Standing(all[myIndex], myIndex + 1) : null,
            all.Count);
    }
}
