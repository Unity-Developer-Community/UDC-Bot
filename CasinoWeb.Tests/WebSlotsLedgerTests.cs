using CasinoWeb.Data;
using CasinoWeb.Games;
using DiscordBot.Domain;
using DiscordBot.Services.Fun.Casino;
using DiscordBot.Services.Logging;
using DiscordBot.Settings;

namespace CasinoWeb.Tests;

/// <summary>The web slots ledger over the fake store: each bet is a bet in play, paid or given back with its slots stake (AC1).</summary>
public sealed class WebSlotsLedgerTests
{
    private const string User = "4242";
    private const long Start = 1000;

    private readonly FakeCasinoDatabase _database = new();
    private readonly RecordingLoggingService _logging = new();
    private readonly FakeWebCasinoStore _store;
    private readonly CasinoService _casino;
    private readonly CasinoSlotsLedger _botLedger;
    private readonly WebSlotsLedger _ledger;

    public WebSlotsLedgerTests()
    {
        var settings = new BotSettings { Casino = new CasinoSettings { StartingTokens = Start } };
        _casino = new CasinoService(_database, _logging, settings);
        _botLedger = new CasinoSlotsLedger(_casino, _database);
        _store = new FakeWebCasinoStore(_database.Repo);
        _ledger = new WebSlotsLedger(_botLedger, _casino, _store, _logging);
    }

    private long Balance => _database.Repo.Users[User].Tokens;

    private static string Key => $"slots:{User}";

    private static Dictionary<string, string> Details(bool respin = false) =>
        respin ? new() { ["game"] = "Slots", [SlotsService.RespinDetail] = "true" } : new() { ["game"] = "Slots" };

    [Fact]
    public async Task A_bet_is_taken_and_recorded_as_the_bet_in_play_of_the_player()
    {
        Assert.True(await _ledger.Reserve(User, 10));

        Assert.Equal(Start - 10, Balance);
        Assert.Equal([new Stake(Key, User, 10)], _store.Stakes);
    }

    [Fact]
    public async Task A_bet_the_balance_cannot_cover_is_refused_and_leaves_no_bet_in_play()
    {
        Assert.False(await _ledger.Reserve(User, Start + 1));

        Assert.Equal(Start, Balance);
        Assert.Empty(_store.Stakes);
    }

    [Fact]
    public async Task A_released_bet_goes_back_and_is_deleted()
    {
        await _ledger.Reserve(User, 10);

        await _ledger.Release(User, 10);

        Assert.Equal(Start, Balance);
        Assert.Empty(_store.Stakes);
        Assert.DoesNotContain(_database.Repo.Transactions, t => t.Kind == TransactionKind.Game);
    }

    [Fact]
    public async Task A_settled_spin_credits_the_payout_records_the_net_and_deletes_the_bet()
    {
        await _ledger.Reserve(User, 10);

        var balance = await _ledger.Settle(User, 30, 20, Details());

        Assert.Equal(Start + 20, balance);
        Assert.Empty(_store.Stakes);
        var row = Assert.Single(_database.Repo.Transactions, t => t.Kind == TransactionKind.Game);
        Assert.Equal(20, row.Amount);
        Assert.Equal("Slots", row.Details!["game"]);
    }

    [Fact]
    public async Task A_free_respin_win_is_credited_with_no_bet_in_play()
    {
        await _ledger.Reserve(User, 10);
        await _ledger.Settle(User, 0, -10, Details());

        var balance = await _ledger.Settle(User, 40, 40, Details(respin: true));

        Assert.Equal(Start - 10 + 40, balance);
        Assert.Empty(_store.Stakes);
        Assert.Equal(40, _database.Repo.Transactions.Last(t => t.Kind == TransactionKind.Game).Amount);
    }

    [Fact]
    public async Task A_spin_whose_bet_is_gone_pays_nothing()
    {
        await _ledger.Reserve(User, 10);
        await _store.GiveBackAsync(User, Key);

        await Assert.ThrowsAsync<InvalidOperationException>(() => _ledger.Settle(User, 30, 20, Details()));

        Assert.Equal(Start, Balance);
        Assert.DoesNotContain(_database.Repo.Transactions, t => t.Kind == TransactionKind.Game);
    }

    [Fact]
    public async Task Releasing_a_bet_that_is_gone_gives_nothing_back()
    {
        await _ledger.Reserve(User, 10);
        await _store.GiveBackAsync(User, Key);

        await _ledger.Release(User, 10);

        Assert.Equal(Start, Balance);
    }

    #region A bet left by an earlier spin

    [Fact]
    public async Task A_bet_left_in_play_by_an_earlier_spin_is_given_back_not_lost_with_the_next_settlement()
    {
        await _ledger.Reserve(User, 10);
        _store.Hold(User, Key, 5); // what a failed settlement or give-back of an earlier spin left under the same key

        var balance = await _ledger.Settle(User, 30, 20, Details());

        Assert.Equal(Start - 10 + 30 + 5, balance);
        Assert.Empty(_store.Stakes);
        Assert.Equal(20, Assert.Single(_database.Repo.Transactions, t => t.Kind == TransactionKind.Game).Amount);
        Assert.Contains(_logging.Lines, l => l.Message.Contains("gave back 5 tokens left in play from an earlier game to user 4242"));
    }

    [Fact]
    public async Task A_winning_settlement_that_fails_takes_the_bet_out_of_play_so_it_is_not_given_back_at_the_next_start()
    {
        await _ledger.Reserve(User, 10);
        _database.Repo.FailAdjust = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => _ledger.Settle(User, 30, 20, Details()));

        // SlotsService logs "the bet was already taken, credit the payout": the bet is spent, nothing is paid.
        Assert.Empty(_store.Stakes);
        Assert.Equal(Start - 10, Balance);
        Assert.DoesNotContain(_database.Repo.Transactions, t => t.Kind == TransactionKind.Game);
    }

    [Fact]
    public async Task A_losing_settlement_that_fails_keeps_the_bet_for_SlotsService_to_give_back()
    {
        await _ledger.Reserve(User, 10);
        _database.Repo.FailAdjust = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => _ledger.Settle(User, 0, -10, Details()));

        Assert.Equal([new Stake(Key, User, 10)], _store.Stakes);
    }

    [Fact]
    public async Task When_the_failed_win_s_bet_cannot_be_taken_out_of_play_the_log_says_to_credit_only_the_payout_minus_the_bet()
    {
        var ledger = new WebSlotsLedger(_botLedger, _casino, new DiscardFailingStore(_store), _logging);
        await ledger.Reserve(User, 10);
        _database.Repo.FailAdjust = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => ledger.Settle(User, 30, 20, Details()));

        Assert.Equal([new Stake(Key, User, 10)], _store.Stakes);
        Assert.Contains(_logging.Lines, l => l.Severity == ExtendedLogSeverity.Error
            && l.Message.Contains("bet of 10 tokens of user 4242")
            && l.Message.Contains("credit only 20 tokens"));
    }

    #endregion

    [Fact]
    public async Task A_real_spin_and_respin_pay_through_the_ledger_and_the_store()
    {
        var random = new ScriptedSlotRandom();
        var slots = new SlotsService(_ledger, random, null, _logging, new FakeTimeProvider(DateTimeOffset.UtcNow));
        int StopOf(int reel, SlotSymbol symbol) => SlotMachine.Reels[reel].ToList().IndexOf(symbol);

        random.Enqueue(StopOf(0, SlotSymbol.Cherry), StopOf(1, SlotSymbol.Lemon), StopOf(2, SlotSymbol.Grape), 0); // a loss with a hold offer
        var spin = await slots.SpinAsync(4242, 10);

        Assert.Equal(SlotsStatus.Ok, spin.Status);
        Assert.Equal(Start - 10, Balance);
        Assert.Empty(_store.Stakes);
        Assert.Equal(-10, _database.Repo.Transactions.Last(t => t.Kind == TransactionKind.Game).Amount);

        slots.ToggleHold(4242, spin.Hold!.OfferId, 0);
        random.Enqueue(StopOf(1, SlotSymbol.Cherry), StopOf(2, SlotSymbol.Lemon)); // a pair pays 2x
        var respin = await slots.RespinAsync(4242, spin.Hold.OfferId);

        Assert.Equal(SlotsStatus.Ok, respin.Status);
        Assert.Equal(Start - 10 + 20, Balance);
        Assert.Empty(_store.Stakes);
        var row = _database.Repo.Transactions.Last(t => t.Kind == TransactionKind.Game);
        Assert.Equal(20, row.Amount);
        Assert.Equal("true", row.Details![SlotsService.RespinDetail]);
    }

    /// <summary>The store, except that taking a bet out of play fails.</summary>
    private sealed class DiscardFailingStore(IWebCasinoStore inner) : IWebCasinoStore
    {
        public Task EnsureTablesAsync(CancellationToken cancellationToken = default) => inner.EnsureTablesAsync(cancellationToken);
        public Task<bool> TryDebitAsync(string userId, string game, long amount) => inner.TryDebitAsync(userId, game, amount);
        public Task<Settlement?> SettleAsync(string userId, string game, long staked, long credited, long recordedAmount, Dictionary<string, string> details) =>
            inner.SettleAsync(userId, game, staked, credited, recordedAmount, details);
        public Task<long> CreditAsync(string userId, long credited, long recordedAmount, Dictionary<string, string> details) =>
            inner.CreditAsync(userId, credited, recordedAmount, details);
        public Task<long> GiveBackAsync(string userId, string game, long? amount = null) => inner.GiveBackAsync(userId, game, amount);
        public Task<long> DiscardAsync(string userId, string game, long amount) => throw new InvalidOperationException("The database is down.");
        public Task<IReadOnlyList<Stake>> GetStakesAsync() => inner.GetStakesAsync();
        public Task SaveGameAsync(string game, byte[] state, DateTimeOffset updatedAt) => inner.SaveGameAsync(game, state, updatedAt);
        public Task DeleteGameAsync(string game) => inner.DeleteGameAsync(game);
        public Task<IReadOnlyList<SavedGame>> GetGamesAsync() => inner.GetGamesAsync();
        public Task DeleteAllGamesAsync() => inner.DeleteAllGamesAsync();
    }
}
