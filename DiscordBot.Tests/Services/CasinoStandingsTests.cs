using System.Reflection;
using Discord;
using DiscordBot.Domain;
using DiscordBot.Extensions;
using DiscordBot.Services.Fun.Casino;

namespace DiscordBot.Tests.Services;

/// <summary>
/// Needs Docker: the per-member game rows and the balance order are SQL, so they run on the real tables. Each test uses its
/// own users, so the tests share one database.
/// </summary>
public class CasinoStandingsTests(CasinoDatabaseFixture db) : IClassFixture<CasinoDatabaseFixture>
{
    private ICasinoRepo Repo => db.Database.CasinoQuery!;

    private static string NewId() => Guid.NewGuid().ToString("N");

    private async Task<string> Account(long tokens = 0)
    {
        var id = NewId();
        await db.Casino.GetOrCreateCasinoUser(id);
        await db.Casino.SetUserTokens(id, tokens, "admin");
        return id;
    }

    private Task Played(string userId, string game, long net, int times = 1) =>
        Task.WhenAll(Enumerable.Range(0, times).Select(_ =>
            Repo.InsertTransaction(TokenTransaction.Create(userId, net, TransactionKind.Game, new Dictionary<string, string> { ["game"] = game }))));

    /// <summary>A Discord user that knows only its ID, which is all <c>GetGameStatistics(IUser)</c> reads.</summary>
    private class UserProxy : DispatchProxy
    {
        public ulong UserId { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name == "get_Id" ? UserId : throw new NotSupportedException(targetMethod?.Name);
    }

    private static IUser DiscordUser(ulong id)
    {
        var user = DispatchProxy.Create<IUser, UserProxy>();
        ((UserProxy)user).UserId = id;
        return user;
    }

    [Fact]
    public async Task EqualBalancesAreRankedByAccount()
    {
        // A balance no other test reaches, so only these three share it.
        var ids = new[] { await Account(8_000_000_000), await Account(8_000_000_000), await Account(8_000_000_000) };
        var richer = await Account(8_000_000_001);

        var all = await db.Casino.GetLeaderboard(int.MaxValue);

        var expected = new[] { richer }.Concat(ids.Order(StringComparer.Ordinal)).ToArray();
        Assert.Equal(expected, all.Select(u => u.UserID).Where(expected.Contains));
    }

    [Fact]
    public async Task OneMembersGameRows_AreOnlyTheirsAndOnlyOfThatKind()
    {
        var me = await Account(100);
        var other = await Account(100);
        await Played(me, "Slots", 10, 2);
        await Played(other, "Slots", 10, 3);
        await db.Casino.UpdateUserTokens(me, 5, TransactionKind.DailyReward);

        var rows = await Repo.GetUserTransactionsOfType(me, nameof(TransactionKind.Game));

        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal(me, r.UserID));
        Assert.All(rows, r => Assert.Equal(TransactionKind.Game, r.Kind));
    }

    [Fact]
    public async Task TheStatistics_CountWinsLossesNetAndAverage_PerGame_MostPlayedFirst()
    {
        var me = await Account(0);
        var other = await Account(0);
        await Played(me, "Texas Hold'em", 100);
        await Played(me, "Texas Hold'em", -20);
        await Played(me, "Slots", 50);
        await Played(me, "Slots", -10, 3);
        await Played(other, "Slots", 7_000, 9);

        var statistics = await db.Casino.GetGameStatistics(me);

        Assert.Equal(["Slots", "Texas Hold'em"], statistics.Select(s => s.GameName));
        var slots = statistics[0];
        Assert.Equal((4, 1, 3, 25.0, 20L, 5.0), (slots.TotalGames, slots.Wins, slots.Losses, slots.WinPercentage, slots.NetProfit, slots.AverageProfit));
        var holdem = statistics[1];
        Assert.Equal((2, 1, 1, 50.0, 80L, 40.0), (holdem.TotalGames, holdem.Wins, holdem.Losses, holdem.WinPercentage, holdem.NetProfit, holdem.AverageProfit));
    }

    [Fact]
    public async Task TheDiscordPath_AndTheIdPath_GiveTheSameStatistics()
    {
        // The Discord path takes a user, whose ID is a number.
        var id = (ulong)Random.Shared.NextInt64(1_000_000, long.MaxValue);
        var me = id.ToString();
        await db.Casino.GetOrCreateCasinoUser(me);
        await Played(me, "Blackjack", 20, 2);
        await Played(me, "Blackjack", -20);
        await Played(me, "Rock Paper Scissors", -5);
        await Played(me, "Poker", 0);

        var viaUser = await db.Casino.GetGameStatistics(DiscordUser(id));
        var viaId = await db.Casino.GetGameStatistics(me);

        Assert.Equal(3, viaId.Count);
        Assert.Equivalent(viaId, viaUser, strict: true);
        Assert.Equal(["Blackjack", "Poker", "Rock Paper Scissors"], viaId.Select(s => s.DisplayName).Order());
    }

    [Fact]
    public void TheFilterNames_AreTheFiveGamesWithTheNamesTheirTransactionsCarry()
    {
        Assert.Equal(["Slots", "Blackjack", "Texas Hold'em", "Rock Paper Scissors", "Poker"], LeaderboardGames.Names);
        Assert.Equal(Enum.GetValues<LeaderboardGame>().Length, LeaderboardGames.Names.Distinct().Count());
    }

    [Theory]
    [InlineData("Slots", "Slots")]
    [InlineData("texas hold'em", "Texas Hold'em")]
    [InlineData("rock PAPER scissors", "Rock Paper Scissors")]
    [InlineData(null, "Unknown Game")]
    public void ADisplayName_CapitalizesEveryWord(string? stored, string shown) =>
        Assert.Equal(shown, new GameStatistics { GameName = stored }.DisplayName);
}
