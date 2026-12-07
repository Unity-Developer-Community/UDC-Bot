using CasinoWeb.Data;
using DiscordBot.Domain;
using DiscordBot.Extensions;
using DiscordBot.Services;
using DiscordBot.Services.Fun.Casino;
using DiscordBot.Settings;
using Npgsql;
using Testcontainers.PostgreSql;

namespace CasinoWeb.Tests.Data;

/// <summary>A throwaway PostgreSQL with the bot's casino tables, created by the code the bot runs at startup, and the casino's own.</summary>
public sealed class WebCasinoDatabaseFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:16-alpine").Build();

    public DatabaseService Database { get; private set; } = null!;
    public CasinoService Casino { get; private set; } = null!;
    public PostgresWebCasinoStore Store { get; private set; } = null!;
    public string ConnectionString => _container.GetConnectionString();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();

        var settings = new BotSettings { DbConnectionString = ConnectionString };
        var logging = new RecordingLoggingService();
        Database = new DatabaseService(logging, settings);
        Casino = new CasinoService(Database, logging, settings);
        Store = new PostgresWebCasinoStore(ConnectionString);

        // DatabaseService creates the tables on a background task.
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (true)
        {
            try
            {
                await Database.CasinoQuery!.TestCasinoConnection();
                await Database.CasinoQuery!.GetRecentTransactions(1); // created right after the users table
                break;
            }
            catch when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(200);
            }
        }

        await Store.EnsureTablesAsync();
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();
}

/// <summary>Needs Docker. Each test uses its own users and games, so the tests share one database.</summary>
public class PostgresWebCasinoStoreTests(WebCasinoDatabaseFixture db) : IClassFixture<WebCasinoDatabaseFixture>
{
    private IWebCasinoStore Store => db.Store;
    private ICasinoRepo Repo => db.Database.CasinoQuery!;

    private async Task<string> NewUser(long tokens)
    {
        var id = Guid.NewGuid().ToString("N");
        await db.Casino.GetOrCreateCasinoUser(id);
        await db.Casino.SetUserTokens(id, tokens, "admin");
        return id;
    }

    private async Task<long> Balance(string id) => (await db.Casino.GetOrCreateCasinoUser(id)).Tokens;

    private static string NewGame() => $"test:{Guid.NewGuid():N}";

    private async Task<long?> HeldBy(string user, string game) =>
        (await Store.GetStakesAsync()).SingleOrDefault(s => s.UserId == user && s.Game == game)?.Amount;

    private async Task<List<TokenTransaction>> GameRows(string user) =>
        (await db.Casino.GetUserTransactionHistory(user, 50)).Where(t => t.Kind == TransactionKind.Game).ToList();

    private static Dictionary<string, string> Details(string game = "Test game") => new() { ["game"] = game };

    private async Task ExecuteAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        await command.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task EnsuringTheTablesAgain_ChangesNothing()
    {
        var user = await NewUser(100);
        var game = NewGame();
        Assert.True(await Store.TryDebitAsync(user, game, 10));

        await Store.EnsureTablesAsync();

        Assert.Equal(10, await HeldBy(user, game));
    }

    [Fact]
    public async Task ADebit_TakesTheTokensAndRecordsTheBetInPlay()
    {
        var user = await NewUser(100);
        var game = NewGame();

        Assert.True(await Store.TryDebitAsync(user, game, 30));

        Assert.Equal(70, await Balance(user));
        Assert.Equal(30, await HeldBy(user, game));
        Assert.Empty(await GameRows(user));
    }

    [Fact]
    public async Task ASecondDebitOfTheSameGame_AddsToTheBet()
    {
        var user = await NewUser(100);
        var game = NewGame();

        Assert.True(await Store.TryDebitAsync(user, game, 30));
        Assert.True(await Store.TryDebitAsync(user, game, 20));

        Assert.Equal(50, await Balance(user));
        Assert.Equal(50, await HeldBy(user, game));
    }

    [Fact]
    public async Task ARefusedDebit_ChangesNothingAndLeavesNoBet()
    {
        var user = await NewUser(100);
        var game = NewGame();
        Assert.True(await Store.TryDebitAsync(user, game, 40));

        Assert.False(await Store.TryDebitAsync(user, game, 61));
        Assert.False(await Store.TryDebitAsync(user, NewGame(), 61));

        Assert.Equal(60, await Balance(user));
        Assert.Equal(40, await HeldBy(user, game));
        Assert.Single(await Store.GetStakesAsync(), s => s.UserId == user);
    }

    [Fact]
    public async Task TwoDebitsOfTheWholeBalance_OnlyOneSucceedsAndOneBetIsRecorded()
    {
        var user = await NewUser(100);

        var results = await Task.WhenAll(Store.TryDebitAsync(user, NewGame(), 100), Store.TryDebitAsync(user, NewGame(), 100));

        Assert.Single(results, r => r);
        Assert.Equal(0, await Balance(user));
        Assert.Equal(100, Assert.Single(await Store.GetStakesAsync(), s => s.UserId == user).Amount);
    }

    [Fact]
    public async Task ASettlement_CreditsRecordsTheNetAndDeletesTheBet()
    {
        var user = await NewUser(100);
        var game = NewGame();
        Assert.True(await Store.TryDebitAsync(user, game, 10));

        var balance = await Store.SettleAsync(user, game, 10, 25, 15, Details());

        Assert.Equal(115, balance!.Balance);
        Assert.Equal(0, balance.LeftInPlay);
        Assert.Equal(115, await Balance(user));
        Assert.Null(await HeldBy(user, game));
        var row = Assert.Single(await GameRows(user));
        Assert.Equal(15, row.Amount);
        Assert.Equal("Test game", row.Details!["game"]);
    }

    [Fact]
    public async Task ASettlementWritesTheSameRowAsUpdateUserTokens()
    {
        var user = await NewUser(100);
        var game = NewGame();
        Assert.True(await Store.TryDebitAsync(user, game, 10));
        var details = new Dictionary<string, string> { ["game"] = "Texas Hold'em", ["jackpot"] = "7" };

        await Store.SettleAsync(user, game, 10, 0, -10, details);
        await db.Casino.UpdateUserTokens(user, 0, TransactionKind.Game, details, recordedAmount: -10);

        var rows = await GameRows(user);
        Assert.Equal(2, rows.Count);
        Assert.Equal(rows[0].Amount, rows[1].Amount);
        Assert.Equal(rows[0].TransactionType, rows[1].TransactionType);
        Assert.Equal(rows[0].Description, rows[1].Description);
        Assert.Equal(rows[0].TargetUserID, rows[1].TargetUserID);
    }

    [Fact]
    public async Task ALossSettlement_RecordsTheNegativeNetAndPaysNothing()
    {
        var user = await NewUser(100);
        var game = NewGame();
        Assert.True(await Store.TryDebitAsync(user, game, 10));

        Assert.Equal(90, (await Store.SettleAsync(user, game, 10, 0, -10, Details()))!.Balance);

        Assert.Equal(-10, Assert.Single(await GameRows(user)).Amount);
    }

    [Fact]
    public async Task ASettlementOfABetAlreadyGone_PaysNothing()
    {
        var user = await NewUser(100);
        var game = NewGame();
        Assert.True(await Store.TryDebitAsync(user, game, 10));
        Assert.Equal(110, (await Store.SettleAsync(user, game, 10, 20, 10, Details()))!.Balance);

        Assert.Null(await Store.SettleAsync(user, game, 10, 20, 10, Details()));
        Assert.Null(await Store.SettleAsync(user, NewGame(), 10, 20, 10, Details()));

        Assert.Equal(110, await Balance(user));
        Assert.Single(await GameRows(user));
    }

    [Fact]
    public async Task TwoSettlementsAtOnce_PayOnce()
    {
        var user = await NewUser(100);
        var game = NewGame();
        Assert.True(await Store.TryDebitAsync(user, game, 10));

        var results = await Task.WhenAll(Store.SettleAsync(user, game, 10, 20, 10, Details()), Store.SettleAsync(user, game, 10, 20, 10, Details()));

        Assert.Single(results, r => r is not null);
        Assert.Equal(110, await Balance(user));
        Assert.Single(await GameRows(user));
    }

    [Fact]
    public async Task AFailedSettlement_ChangesNothing()
    {
        // The bet exists but the balance row does not: the credit throws, and the rollback keeps the bet and writes no row.
        var user = Guid.NewGuid().ToString("N");
        var game = NewGame();
        await ExecuteAsync(
            $"INSERT INTO {PostgresWebCasinoStore.StakesTable} (Game, UserId, Amount, UpdatedAt) VALUES (@game, @user, 10, now())",
            ("game", game), ("user", user));

        await Assert.ThrowsAnyAsync<Exception>(() => Store.SettleAsync(user, game, 10, 20, 10, Details()));

        Assert.Equal(10, await HeldBy(user, game));
        Assert.Empty(await Repo.GetUserTransactionHistory(user, 10));
    }

    [Fact]
    public async Task ASettlement_GivesBackWhatAnEarlierGameLeftUnderTheSameKey()
    {
        var user = await NewUser(100);
        var game = NewGame();
        Assert.True(await Store.TryDebitAsync(user, game, 10)); // left by an earlier game
        Assert.True(await Store.TryDebitAsync(user, game, 10)); // this game's own bet

        var settlement = await Store.SettleAsync(user, game, 10, 25, 15, Details());

        Assert.Equal(new Settlement(80 + 25 + 10, 10), settlement);
        Assert.Equal(115, await Balance(user));
        Assert.Null(await HeldBy(user, game));
        Assert.Equal(15, Assert.Single(await GameRows(user)).Amount);
    }

    [Fact]
    public async Task ADiscard_LowersTheBetWithoutPayingAndTheLastOneDeletesIt()
    {
        var user = await NewUser(100);
        var game = NewGame();
        Assert.True(await Store.TryDebitAsync(user, game, 40));

        Assert.Equal(15, await Store.DiscardAsync(user, game, 15));
        Assert.Equal(25, await HeldBy(user, game));
        Assert.Equal(25, await Store.DiscardAsync(user, game, 500));
        Assert.Null(await HeldBy(user, game));
        Assert.Equal(0, await Store.DiscardAsync(user, game, 5));

        Assert.Equal(60, await Balance(user));
        Assert.Empty(await GameRows(user));
    }

    [Fact]
    public async Task AFailedGiveBack_ChangesNothing()
    {
        // The bet exists but the balance row does not: the credit throws, and the rollback keeps the whole bet.
        var user = Guid.NewGuid().ToString("N");
        var game = NewGame();
        await ExecuteAsync(
            $"INSERT INTO {PostgresWebCasinoStore.StakesTable} (Game, UserId, Amount, UpdatedAt) VALUES (@game, @user, 10, now())",
            ("game", game), ("user", user));

        await Assert.ThrowsAnyAsync<Exception>(() => Store.GiveBackAsync(user, game, 4));
        await Assert.ThrowsAnyAsync<Exception>(() => Store.GiveBackAsync(user, game));

        Assert.Equal(10, await HeldBy(user, game));
    }

    [Fact]
    public async Task AGiveBack_ReturnsTheWholeBetWithoutAHistoryRow()
    {
        var user = await NewUser(100);
        var game = NewGame();
        Assert.True(await Store.TryDebitAsync(user, game, 40));
        var rowsBefore = (await db.Casino.GetUserTransactionHistory(user, 50)).Count;

        Assert.Equal(40, await Store.GiveBackAsync(user, game));

        Assert.Equal(100, await Balance(user));
        Assert.Null(await HeldBy(user, game));
        Assert.Equal(rowsBefore, (await db.Casino.GetUserTransactionHistory(user, 50)).Count);
    }

    [Fact]
    public async Task APartialGiveBack_LowersTheBetAndTheLastOneDeletesIt()
    {
        var user = await NewUser(100);
        var game = NewGame();
        Assert.True(await Store.TryDebitAsync(user, game, 40));

        Assert.Equal(15, await Store.GiveBackAsync(user, game, 15));
        Assert.Equal(25, await HeldBy(user, game));
        Assert.Equal(75, await Balance(user));

        Assert.Equal(25, await Store.GiveBackAsync(user, game, 25));
        Assert.Null(await HeldBy(user, game));
        Assert.Equal(100, await Balance(user));
    }

    [Fact]
    public async Task AGiveBackNeverReturnsMoreThanTheBetHolds()
    {
        var user = await NewUser(100);
        var game = NewGame();
        Assert.True(await Store.TryDebitAsync(user, game, 40));

        Assert.Equal(40, await Store.GiveBackAsync(user, game, 500));

        Assert.Equal(100, await Balance(user));
    }

    [Fact]
    public async Task AGiveBackOfABetAlreadyGone_PaysNothing()
    {
        var user = await NewUser(100);
        var game = NewGame();
        Assert.True(await Store.TryDebitAsync(user, game, 40));
        Assert.Equal(40, await Store.GiveBackAsync(user, game));

        Assert.Equal(0, await Store.GiveBackAsync(user, game));
        Assert.Equal(0, await Store.GiveBackAsync(user, game, 40));
        Assert.Equal(0, await Store.GiveBackAsync(user, NewGame(), 40));

        Assert.Equal(100, await Balance(user));
    }

    [Fact]
    public async Task AGiveBackAfterASettlement_PaysNothing()
    {
        var user = await NewUser(100);
        var game = NewGame();
        Assert.True(await Store.TryDebitAsync(user, game, 40));
        await Store.SettleAsync(user, game, 40, 0, -40, Details());

        Assert.Equal(0, await Store.GiveBackAsync(user, game));

        Assert.Equal(60, await Balance(user));
    }

    [Fact]
    public async Task ACreditWithoutABet_AddsTheTokensAndRecordsTheRow()
    {
        var user = await NewUser(100);

        Assert.Equal(130, await Store.CreditAsync(user, 30, 30, new Dictionary<string, string> { ["game"] = "Slots", ["respin"] = "true" }));

        Assert.Equal(130, await Balance(user));
        var row = Assert.Single(await GameRows(user));
        Assert.Equal(30, row.Amount);
        Assert.Equal("true", row.Details!["respin"]);
        Assert.DoesNotContain(await Store.GetStakesAsync(), s => s.UserId == user);
    }

    [Fact]
    public async Task TheBetsInPlayAreListedWithTheirUserGameAndAmount()
    {
        var user = await NewUser(100);
        var game = NewGame();
        Assert.True(await Store.TryDebitAsync(user, game, 12));

        Assert.Contains(new Stake(game, user, 12), await Store.GetStakesAsync());
    }

    [Fact]
    public async Task SavingAGame_ReplacesItsStateAndKeepsTheSaveTime()
    {
        var game = NewGame();
        var first = DateTimeOffset.UtcNow.AddMinutes(-5);
        var second = DateTimeOffset.UtcNow;

        await Store.SaveGameAsync(game, [1, 2, 3], first);
        await Store.SaveGameAsync(game, [4, 5], second);

        var saved = Assert.Single(await Store.GetGamesAsync(), g => g.Game == game);
        Assert.Equal([4, 5], saved.State);
        Assert.InRange((saved.UpdatedAt - second).Duration(), TimeSpan.Zero, TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public async Task DeletingAGame_RemovesOnlyThatGame()
    {
        var kept = NewGame();
        var deleted = NewGame();
        await Store.SaveGameAsync(kept, [1], DateTimeOffset.UtcNow);
        await Store.SaveGameAsync(deleted, [2], DateTimeOffset.UtcNow);

        await Store.DeleteGameAsync(deleted);
        await Store.DeleteGameAsync(deleted);

        var games = (await Store.GetGamesAsync()).Select(g => g.Game).ToList();
        Assert.Contains(kept, games);
        Assert.DoesNotContain(deleted, games);
    }

    [Fact]
    public async Task DeletingTheSavedGames_EmptiesTheGamesTable()
    {
        await ExecuteAsync(
            $"INSERT INTO {PostgresWebCasinoStore.GamesTable} (Game, State, UpdatedAt) VALUES ('poker:1', @state, now())",
            ("state", new byte[] { 1, 2, 3 }));

        await Store.DeleteAllGamesAsync();

        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        await using var count = new NpgsqlCommand($"SELECT COUNT(*) FROM {PostgresWebCasinoStore.GamesTable}", connection);
        Assert.Equal(0L, await count.ExecuteScalarAsync());
    }
}
