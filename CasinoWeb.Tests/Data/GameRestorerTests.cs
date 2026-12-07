using CasinoWeb.Data;
using CasinoWeb.Tests.Tables;
using DiscordBot.Domain;
using DiscordBot.Services.Logging;

namespace CasinoWeb.Tests.Data;

/// <summary>What the casino does at start with the bets a stop or a crash left in play (AC2) and with the games it saved (AC11, AC12).</summary>
public sealed class GameRestorerTests
{
    private readonly SharedStorage _storage = new();
    private readonly GameRestorer _restorer;
    private readonly Casino _casino;

    public GameRestorerTests()
    {
        _casino = new Casino(_storage);
        _restorer = _casino.Restorer;
    }

    private FakeWebCasinoStore Store => _storage.Store;

    private RecordingLoggingService Logging => _storage.Logging;

    private long Balance(string user) => _storage.Database.Repo.Users[user].Tokens;

    private async Task<bool> TakeAsync(string user, string game, long amount, long balance = 1000)
    {
        _storage.Database.Repo.Users.TryAdd(user, new CasinoUser { UserID = user, Tokens = balance });
        return await Store.TryDebitAsync(user, game, amount);
    }

    [Fact]
    public async Task The_tables_are_created_before_anything_else()
    {
        await _restorer.StartAsync(CancellationToken.None);

        Assert.True(Store.TablesEnsured);
    }

    [Fact]
    public async Task Every_bet_in_play_no_game_holds_is_given_back_and_logged_with_its_user_game_and_amount()
    {
        await TakeAsync("1", "poker:3:12", 30);
        await TakeAsync("2", "poker:3:12", 50);
        await TakeAsync("1", "slots:1", 7);
        await TakeAsync("3", "blackjack:9d6b4a2e-0000-0000-0000-000000000001", 100);

        await _restorer.StartAsync(CancellationToken.None);

        Assert.Empty(Store.Stakes);
        Assert.Equal(1000, Balance("1"));
        Assert.Equal(1000, Balance("2"));
        Assert.Equal(1000, Balance("3"));
        Assert.Contains(Logging.Lines, l => l.Message.Contains("gave back 30 tokens to user 1, game poker:3:12"));
        Assert.Contains(Logging.Lines, l => l.Message.Contains("gave back 50 tokens to user 2, game poker:3:12"));
        Assert.Contains(Logging.Lines, l => l.Message.Contains("gave back 7 tokens to user 1, game slots:1"));
        Assert.Contains(Logging.Lines, l => l.Message.Contains("gave back 100 tokens to user 3, game blackjack:9d6b4a2e-0000-0000-0000-000000000001"));
    }

    [Fact]
    public async Task Giving_back_leaves_no_history_row()
    {
        await TakeAsync("1", "poker:1:1", 30);

        await _restorer.StartAsync(CancellationToken.None);

        Assert.Empty(_storage.Database.Repo.Transactions);
    }

    [Fact]
    public async Task A_saved_game_this_casino_does_not_restore_is_dropped_and_logged()
    {
        await Store.SaveGameAsync("blackjack:abc", [1, 2, 3], DateTimeOffset.UtcNow);

        await _restorer.StartAsync(CancellationToken.None);

        Assert.Empty(Store.Games);
        Assert.Contains(Logging.Lines, l => l.Message.Contains("dropped the saved game blackjack:abc"));
    }

    [Fact]
    public async Task A_second_start_has_nothing_to_give_back()
    {
        await TakeAsync("1", "poker:1:1", 30);
        await _restorer.StartAsync(CancellationToken.None);
        var lines = Logging.Lines.Count;

        await _restorer.StartAsync(CancellationToken.None);

        Assert.Equal(1000, Balance("1"));
        Assert.Equal(lines, Logging.Lines.Count);
    }

    [Fact]
    public async Task A_bet_that_cannot_be_given_back_stays_in_play_and_the_others_are_still_given_back()
    {
        await TakeAsync("1", "poker:1:1", 30);
        await TakeAsync("2", "poker:1:1", 50);
        _storage.Database.Repo.Users.Remove("1"); // its balance row is gone: the give-back fails

        await _restorer.StartAsync(CancellationToken.None);

        Assert.Equal(1000, Balance("2"));
        var left = Assert.Single(Store.Stakes);
        Assert.Equal(new Stake("poker:1:1", "1", 30), left);
        Assert.Contains(Logging.Lines, l => l.Severity == ExtendedLogSeverity.Error && l.Message.Contains("giving back 30 tokens to user 1, game poker:1:1"));
    }

    [Fact]
    public async Task A_database_whose_saved_games_cannot_be_read_stops_the_start()
    {
        var restorer = new GameRestorer(new UnreadableStore(failGames: true), _casino.Saves, _casino.Tables, _casino.Blackjack, _casino.Slots, _storage.Clock, Logging);

        await Assert.ThrowsAsync<InvalidOperationException>(() => restorer.StartAsync(CancellationToken.None));
    }

    [Fact]
    public async Task A_database_whose_bets_in_play_cannot_be_read_stops_the_start()
    {
        var restorer = new GameRestorer(new UnreadableStore(failGames: false), _casino.Saves, _casino.Tables, _casino.Blackjack, _casino.Slots, _storage.Clock, Logging);

        await Assert.ThrowsAsync<InvalidOperationException>(() => restorer.StartAsync(CancellationToken.None));
    }

    private sealed class UnreadableStore(bool failGames) : IWebCasinoStore
    {
        public Task EnsureTablesAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<Stake>> GetStakesAsync() => throw new InvalidOperationException("The database is down.");
        public Task<IReadOnlyList<SavedGame>> GetGamesAsync() => failGames ? throw new InvalidOperationException("The database is down.") : Task.FromResult<IReadOnlyList<SavedGame>>([]);
        public Task<bool> TryDebitAsync(string userId, string game, long amount) => throw new NotSupportedException();
        public Task<Settlement?> SettleAsync(string userId, string game, long staked, long credited, long recordedAmount, Dictionary<string, string> details) => throw new NotSupportedException();
        public Task<long> DiscardAsync(string userId, string game, long amount) => throw new NotSupportedException();
        public Task<long> CreditAsync(string userId, long credited, long recordedAmount, Dictionary<string, string> details) => throw new NotSupportedException();
        public Task<long> GiveBackAsync(string userId, string game, long? amount = null) => throw new NotSupportedException();
        public Task SaveGameAsync(string game, byte[] state, DateTimeOffset updatedAt) => throw new NotSupportedException();
        public Task DeleteGameAsync(string game) => throw new NotSupportedException();
    }
}
