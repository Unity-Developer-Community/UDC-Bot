using CasinoWeb.Data;
using DiscordBot.Domain;
using DiscordBot.Services.Logging;

namespace CasinoWeb.Tests.Data;

/// <summary>What the casino does at start with the bets a stop or a crash left in play (AC2).</summary>
public sealed class StartupRecoveryTests
{
    private readonly FakeCasinoRepo _repo = new();
    private readonly FakeWebCasinoStore _store;
    private readonly RecordingLoggingService _logging = new();
    private readonly StartupRecovery _recovery;

    public StartupRecoveryTests()
    {
        _store = new FakeWebCasinoStore(_repo);
        _recovery = new StartupRecovery(_store, _logging);
    }

    private long Balance(string user) => _repo.Users[user].Tokens;

    private async Task<bool> TakeAsync(string user, string game, long amount, long balance = 1000)
    {
        _repo.Users.TryAdd(user, new CasinoUser { UserID = user, Tokens = balance });
        return await _store.TryDebitAsync(user, game, amount);
    }

    [Fact]
    public async Task The_tables_are_created_before_anything_else()
    {
        await _recovery.StartAsync(CancellationToken.None);

        Assert.True(_store.TablesEnsured);
    }

    [Fact]
    public async Task Every_bet_in_play_is_given_back_and_logged_with_its_user_game_and_amount()
    {
        await TakeAsync("1", "poker:3:12", 30);
        await TakeAsync("2", "poker:3:12", 50);
        await TakeAsync("1", "slots:1", 7);
        await TakeAsync("3", "blackjack:9d6b4a2e-0000-0000-0000-000000000001", 100);

        await _recovery.StartAsync(CancellationToken.None);

        Assert.Empty(_store.Stakes);
        Assert.Equal(1000, Balance("1"));
        Assert.Equal(1000, Balance("2"));
        Assert.Equal(1000, Balance("3"));
        Assert.Contains(_logging.Lines, l => l.Message.Contains("gave back 30 tokens to user 1, game poker:3:12"));
        Assert.Contains(_logging.Lines, l => l.Message.Contains("gave back 50 tokens to user 2, game poker:3:12"));
        Assert.Contains(_logging.Lines, l => l.Message.Contains("gave back 7 tokens to user 1, game slots:1"));
        Assert.Contains(_logging.Lines, l => l.Message.Contains("gave back 100 tokens to user 3, game blackjack:9d6b4a2e-0000-0000-0000-000000000001"));
    }

    [Fact]
    public async Task Giving_back_leaves_no_history_row()
    {
        await TakeAsync("1", "poker:1:1", 30);

        await _recovery.StartAsync(CancellationToken.None);

        Assert.Empty(_repo.Transactions);
    }

    [Fact]
    public async Task Every_saved_game_is_deleted()
    {
        await _recovery.StartAsync(CancellationToken.None);

        Assert.Equal(1, _store.DeletedGamesCount);
    }

    [Fact]
    public async Task A_second_start_has_nothing_to_give_back()
    {
        await TakeAsync("1", "poker:1:1", 30);
        await _recovery.StartAsync(CancellationToken.None);
        var lines = _logging.Lines.Count;

        await _recovery.StartAsync(CancellationToken.None);

        Assert.Equal(1000, Balance("1"));
        Assert.Equal(lines, _logging.Lines.Count);
    }

    [Fact]
    public async Task A_bet_that_cannot_be_given_back_stays_in_play_and_the_others_are_still_given_back()
    {
        await TakeAsync("1", "poker:1:1", 30);
        await TakeAsync("2", "poker:1:1", 50);
        _repo.Users.Remove("1"); // its balance row is gone: the give-back fails

        await _recovery.StartAsync(CancellationToken.None);

        Assert.Equal(1000, Balance("2"));
        var left = Assert.Single(_store.Stakes);
        Assert.Equal(new Stake("poker:1:1", "1", 30), left);
        Assert.Contains(_logging.Lines, l => l.Severity == ExtendedLogSeverity.Error && l.Message.Contains("giving back 30 tokens to user 1, game poker:1:1"));
    }

    [Fact]
    public async Task A_database_that_cannot_be_read_stops_the_start()
    {
        var recovery = new StartupRecovery(new UnreadableStore(), _logging);

        await Assert.ThrowsAsync<InvalidOperationException>(() => recovery.StartAsync(CancellationToken.None));
    }

    private sealed class UnreadableStore : IWebCasinoStore
    {
        public Task EnsureTablesAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<IReadOnlyList<Stake>> GetStakesAsync() => throw new InvalidOperationException("The database is down.");
        public Task<bool> TryDebitAsync(string userId, string game, long amount) => throw new NotSupportedException();
        public Task<Settlement?> SettleAsync(string userId, string game, long staked, long credited, long recordedAmount, Dictionary<string, string> details) => throw new NotSupportedException();
        public Task<long> DiscardAsync(string userId, string game, long amount) => throw new NotSupportedException();
        public Task<long> CreditAsync(string userId, long credited, long recordedAmount, Dictionary<string, string> details) => throw new NotSupportedException();
        public Task<long> GiveBackAsync(string userId, string game, long? amount = null) => throw new NotSupportedException();
        public Task SaveGameAsync(string game, byte[] state, DateTimeOffset updatedAt) => throw new NotSupportedException();
        public Task DeleteGameAsync(string game) => throw new NotSupportedException();
        public Task<IReadOnlyList<SavedGame>> GetGamesAsync() => throw new NotSupportedException();
        public Task DeleteAllGamesAsync() => throw new NotSupportedException();
    }
}
