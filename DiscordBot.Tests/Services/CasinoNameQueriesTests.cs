using DiscordBot.Domain;
using DiscordBot.Extensions;
using DiscordBot.Services.Fun.Casino;

namespace DiscordBot.Tests.Services;

/// <summary>Needs Docker: the name searches and the keyset history run as SQL, so they are checked on the real tables.</summary>
public class CasinoNameQueriesTests(CasinoDatabaseFixture db) : IClassFixture<CasinoDatabaseFixture>
{
    private ICasinoRepo Repo => db.Database.CasinoQuery!;

    private static string NewTag() => Guid.NewGuid().ToString("N")[..10];

    private async Task<string> Account(string? name)
    {
        var id = Guid.NewGuid().ToString("N");
        await db.Casino.GetOrCreateCasinoUser(id);
        await Repo.SetDisplayName(id, name);
        return id;
    }

    private async Task<string[]> Search(string text, string except = "none", int limit = 10) =>
        [.. (await Repo.SearchCasinoUsersByName(text, except, limit)).Select(u => u.DisplayName!)];

    [Fact]
    public async Task ASearch_IgnoresCase_ListsNamesStartingWithTheTextFirst_ThenAlphabetical()
    {
        var tag = NewTag();
        await Account($"Zoe {tag}");
        await Account($"{tag}zed");
        await Account($"Amy {tag}");
        await Account($"{tag}alpha");
        await Account("Someone else");

        var found = await Search(tag.ToUpperInvariant());

        Assert.Equal([$"{tag}alpha", $"{tag}zed", $"Amy {tag}", $"Zoe {tag}"], found);
    }

    [Fact]
    public async Task ASearch_TakesPercentAndUnderscoreLiterally()
    {
        var tag = NewTag();
        await Account($"x%{tag}");
        await Account($"xy{tag}");
        await Account($"x_{tag}");

        Assert.Equal([$"x%{tag}"], await Search($"%{tag}"));
        Assert.Equal([$"x_{tag}"], await Search($"_{tag}"));
    }

    [Fact]
    public async Task ASearch_SkipsUnnamedAccounts_AndTheMemberThemselves()
    {
        var tag = NewTag();
        var me = await Account($"{tag} me");
        await Account($"{tag} other");
        await Account(null);

        var found = await Search(tag, except: me);

        Assert.Equal([$"{tag} other"], found);
    }

    [Fact]
    public async Task ASearch_ReturnsAtMostTheLimit()
    {
        var tag = NewTag();
        for (var i = 0; i < 12; i++)
            await Account($"{tag} {i:00}");

        var found = await Search(tag, limit: 10);

        Assert.Equal(10, found.Length);
        Assert.Equal($"{tag} 00", found[0]);
    }

    [Fact]
    public async Task TheNamesOfSeveralAccounts_ComeInOneQuery_WithoutTheUnnamedOnes()
    {
        var named = await Account("Ada");
        var gone = await Account(null);

        var names = await Repo.GetNamedCasinoUsers([named, gone, "no-such-account"]);

        var only = Assert.Single(names);
        Assert.Equal((named, "Ada"), (only.UserID, only.DisplayName));
    }

    [Fact]
    public async Task AnEmptyListOfAccounts_HasNoNames()
    {
        Assert.Empty(await Repo.GetNamedCasinoUsers([]));
    }

    [Fact]
    public async Task TheHistory_IsPagedByIdNewestFirst_AndNewRowsNeverShiftAPage()
    {
        var user = await Account("Ada");
        for (var i = 1; i <= 7; i++)
            await Casino().UpdateUserTokens(user, i, TransactionKind.DailyReward);

        var first = await Repo.GetUserTransactionsBefore(user, int.MaxValue, 3);
        // A row arrives between the two pages.
        await Casino().UpdateUserTokens(user, 100, TransactionKind.DailyReward);
        var second = await Repo.GetUserTransactionsBefore(user, first[^1].Id, 3);
        var third = await Repo.GetUserTransactionsBefore(user, second[^1].Id, 3);

        Assert.Equal([7L, 6, 5], first.Select(t => t.Amount));
        Assert.Equal([4L, 3, 2], second.Select(t => t.Amount));
        // The account's first row is its creation.
        Assert.Equal([1L, db.Settings.Casino.StartingTokens], third.Select(t => t.Amount));
    }

    [Fact]
    public async Task TheHistory_HoldsOnlyTheUsersOwnRows()
    {
        var ada = await Account("Ada");
        var grace = await Account("Grace");
        await Casino().UpdateUserTokens(grace, 5, TransactionKind.DailyReward);

        var rows = await Repo.GetUserTransactionsBefore(ada, int.MaxValue, 20);

        Assert.All(rows, row => Assert.Equal(ada, row.UserID));
    }

    private CasinoService Casino() => db.Casino;
}
