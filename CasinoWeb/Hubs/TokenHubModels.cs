using CasinoWeb.Tokens;
using DiscordBot.Domain;

namespace CasinoWeb.Hubs;

/// <summary>A gift recipient the search lists. The ID is text: Discord IDs exceed JavaScript's safe integers.</summary>
public sealed record MemberDto(string Id, string Name)
{
    public static MemberDto From(MemberMatch member) => new(member.UserId, member.Name);
}

/// <param name="Status"><c>ok</c>, <c>invalidAmount</c>, <c>insufficientTokens</c>, <c>self</c>, <c>unknownRecipient</c> or <c>failed</c>; a refusal changes nothing.</param>
/// <param name="Balance">The sender's balance after an <c>ok</c> gift, <c>null</c> when it could not be read and for any other status.</param>
/// <param name="RecipientName">Who received it, for <c>ok</c>.</param>
public sealed record GiftResultDto(string Status, long? Balance, string RecipientName)
{
    public static GiftResultDto From(GiftResult result) => new(
        result.Status switch
        {
            GiftStatus.Ok => "ok",
            GiftStatus.InvalidAmount => "invalidAmount",
            GiftStatus.InsufficientTokens => "insufficientTokens",
            GiftStatus.Self => "self",
            GiftStatus.UnknownRecipient => "unknownRecipient",
            _ => "failed",
        },
        result.Status == GiftStatus.Ok ? result.SenderBalance : null,
        result.RecipientName);
}

/// <param name="Id">The row's ID; the next page is asked for with the last row's.</param>
/// <param name="Emoji">The row's emoji and title are the words of <c>/casino tokens history</c>.</param>
public sealed record HistoryRowDto(int Id, string Emoji, string Title, string Description, long Amount, DateTimeOffset CreatedAt)
{
    public static HistoryRowDto From(HistoryRow row) => new(row.Id, row.Emoji, row.Title, row.Description, row.Amount, row.CreatedAt);
}

/// <param name="HasMore">Whether older rows exist.</param>
public sealed record HistoryPageDto(IReadOnlyList<HistoryRowDto> Rows, bool HasMore)
{
    public static HistoryPageDto From(HistoryPage page) => new([.. page.Rows.Select(HistoryRowDto.From)], page.HasMore);
}

/// <summary>Pushed as <c>BalanceChanged</c> to the member's connections when a gift reaches them.</summary>
/// <param name="Balance">The balance after the gift.</param>
public sealed record BalanceChangedDto(long Balance, GiftNoticeDto? Gift);

/// <param name="From">The giver's name.</param>
public sealed record GiftNoticeDto(string From, long Amount);

/// <summary>One game of <c>/casino statistics</c>, with its numbers.</summary>
/// <param name="Game">The game's name as the statistics list it.</param>
/// <param name="WinPercentage">0 to 100.</param>
/// <param name="NetProfit">Won minus lost tokens.</param>
public sealed record GameStatisticDto(string Game, int TotalGames, int Wins, int Losses, double WinPercentage, long NetProfit, double AverageProfit)
{
    public static GameStatisticDto From(GameStatistics statistics) => new(
        statistics.DisplayName, statistics.TotalGames, statistics.Wins, statistics.Losses, statistics.WinPercentage, statistics.NetProfit, statistics.AverageProfit);
}

public sealed record TokenStandingDto(int Rank, string Name, long Tokens, bool IsYou)
{
    public static TokenStandingDto From(TokenStanding standing) => new(standing.Rank, standing.Name, standing.Tokens, standing.IsYou);
}

/// <param name="You">The caller's own row when outside <paramref name="Top"/>.</param>
public sealed record TokenLeaderboardDto(IReadOnlyList<TokenStandingDto> Top, TokenStandingDto? You, int TotalPlayers)
{
    public static TokenLeaderboardDto From(TokenLeaderboard board) =>
        new([.. board.Top.Select(TokenStandingDto.From)], board.You is { } you ? TokenStandingDto.From(you) : null, board.TotalPlayers);
}

/// <param name="Score">Win rate × log10(games + 1), the ranking of <c>/casino leaderboard</c>.</param>
/// <param name="WinPercentage">0 to 100.</param>
public sealed record GameStandingDto(int Rank, string Name, double Score, int TotalGames, int Wins, int Losses, double WinPercentage, long NetProfit, bool IsYou)
{
    public static GameStandingDto From(GameStanding standing) => new(
        standing.Rank, standing.Name, standing.Score, standing.TotalGames, standing.Wins, standing.Losses, standing.WinPercentage, standing.NetProfit, standing.IsYou);
}

/// <param name="You">The caller's own row when outside <paramref name="Top"/>.</param>
public sealed record GameLeaderboardDto(IReadOnlyList<GameStandingDto> Top, GameStandingDto? You, int TotalPlayers)
{
    public static GameLeaderboardDto From(GameLeaderboard board) =>
        new([.. board.Top.Select(GameStandingDto.From)], board.You is { } you ? GameStandingDto.From(you) : null, board.TotalPlayers);
}
