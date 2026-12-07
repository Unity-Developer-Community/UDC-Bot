using System.Text;
using System.Text.Json;
using CasinoWeb.Configuration;
using CasinoWeb.Data;
using CasinoWeb.Games.Poker;
using CasinoWeb.Tables;
using CasinoWeb.Tests.Poker;
using DiscordBot.Domain;
using DiscordBot.Services.Fun.Casino;
using DiscordBot.Services.Logging;
using DiscordBot.Settings;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace CasinoWeb.Tests.Tables;

/// <summary>
/// What the tables write to the store: the whole table after each change, protected, and a finished hand saved before anyone is
/// paid. Same table as <see cref="TableServiceTests"/>: Ann at seat 0 and Bob at seat 1 of a 5/10 table, Ann posts the small
/// blind and acts first.
/// </summary>
public sealed class TableSavesTests
{
    private const ulong Ann = 1;
    private const ulong Bob = 2;
    private const string Key = "poker:1";

    private readonly FakeCasinoDatabase _database = new();
    private readonly RecordingLoggingService _logging = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly BotSettings _settings = new() { Casino = new CasinoSettings { Enabled = true, StartingTokens = 1000 } };
    private readonly CasinoHostOptions _host = new() { AllowAiSeats = true };
    private readonly Queue<List<Card>> _decks = new();
    private readonly FakeWebCasinoStore _store;
    private readonly GameSaves _saves;
    private readonly CountingNotifier _notifier = new();
    private readonly TableService _tables;

    public TableSavesTests()
    {
        _store = new FakeWebCasinoStore(_database.Repo);
        _saves = new GameSaves(_store, new EphemeralDataProtectionProvider());
        var ledger = new TableLedger(new CasinoService(_database, _logging, _settings), _store, _logging);
        _tables = new TableService(
            ledger, _saves, _settings, Options.Create(_host), _clock, _logging, new PresenceTracker(), _notifier,
            (_, stakes) => new PokerTableGame(stakes, () => _decks.Count > 0 ? _decks.Dequeue() : HoldemDeck.Shuffled()));
    }

    private long BalanceOf(ulong user) => _database.Repo.Users[user.ToString()].Tokens;

    private List<TokenTransaction> GameTransactions => _database.Repo.Transactions.Where(t => t.Kind == TransactionKind.Game).ToList();

    private TableSnapshot Saved() => _saves.Read<TableSnapshot>(_store.Games[Key].State);

    private PokerGameSnapshot SavedPoker() => Assert.IsType<PokerGameSnapshot>(Saved().Game);

    /// <summary>Ann and Bob at table 1 with the first hand dealt: Ann has aces, Bob kings.</summary>
    private async Task StartHeadsUpHandAsync(string annName = "Ann")
    {
        _decks.Enqueue(HoldemTestKit.Deck(0, 2, null, "2h 7s 9h Js 3d"));
        Assert.True((await _tables.CreateAsync(Ann, annName, TableGameKind.Poker, 10)).Ok);
        Assert.True((await _tables.SitAsync(Bob, "Bob", 1, null)).Ok);
        await _tables.TickAsync();
        Assert.True(Saved().Hand is { Finished: false });
    }

    [Fact]
    public async Task Creating_a_table_saves_it_with_its_seats_and_stakes()
    {
        await _tables.CreateAsync(Ann, "Ann", TableGameKind.Poker, 10);

        var table = Saved();
        Assert.Equal((1, new TableStakes(5, 10), 0, 0), (table.Id, table.Stakes, table.HandNumber, table.AiCount));
        Assert.Equal(new SeatSnapshot(0, Ann, "Ann", 0, false), Assert.Single(table.Seats));
        Assert.Null(table.Hand);
        Assert.Equal(new PokerGameSnapshot(-1, -1, null), table.Game);
        Assert.Equal(_clock.GetUtcNow(), _store.Games[Key].UpdatedAt);
    }

    [Fact]
    public async Task The_snapshot_holds_the_running_hand_with_a_player_who_left_and_an_ai_seat()
    {
        _decks.Enqueue(HoldemTestKit.Deck(0, 3, null, "2h 7s 9h Js 3d"));
        await _tables.CreateAsync(Ann, "Ann", TableGameKind.Poker, 10);
        await _tables.SitAsync(Bob, "Bob", 1, null);
        await _tables.AddAiAsync(Ann);
        await _tables.TickAsync();

        // Seat 1 posts the small blind and seat 2 (the AI) the big blind; Ann calls, then Bob walks away.
        Assert.True((await _tables.ActAsync(Ann, "call")).Ok);
        await _tables.LeaveAsync(Bob);

        var table = Saved();
        Assert.Equal([new SeatSnapshot(0, Ann, "Ann", 0, false), new SeatSnapshot(2, null, "AI 1", 0, false)], table.Seats);
        Assert.True(table.Seats[1].IsAi);
        Assert.Equal((1, 1), (table.HandNumber, table.AiCount));
        var hand = table.Hand!;
        Assert.Equal((1, false, false), (hand.Number, hand.Finished, hand.Settled));
        Assert.Equal(
            [new ParticipantSnapshot(0, Ann, 10), new ParticipantSnapshot(1, Bob, 5), new ParticipantSnapshot(2, null, 0)],
            hand.Participants);

        var game = Assert.IsType<PokerGameSnapshot>(table.Game);
        Assert.Equal((0, -1), (game.Button, game.PreviousButton));
        var record = game.Hand!;
        Assert.Equal(0, record.Button);
        Assert.Equal((5L, 10L), (record.SmallBlind, record.BigBlind));
        Assert.Equal([new HoldemSeat(0, 1000), new HoldemSeat(1, 1000), new HoldemSeat(2, 1000)], record.Seats);
        Assert.Equal(11, record.Deck.Count);
        Assert.Equal([new PokerMove(PokerMoveKind.Act, 0, HoldemActionKind.Call), new PokerMove(PokerMoveKind.Forfeit, 1)], record.Moves);
    }

    [Fact]
    public async Task A_refused_call_is_not_journaled()
    {
        await StartHeadsUpHandAsync();

        // Bob acts out of turn, and Ann asks for a raise below the minimum.
        Assert.Equal(TableStatus.Refused, (await _tables.ActAsync(Bob, "check")).Status);
        Assert.Equal(TableStatus.Refused, (await _tables.ActAsync(Ann, "raise", 11)).Status);

        Assert.Empty(SavedPoker().Hand!.Moves);
    }

    [Fact]
    public async Task The_table_is_saved_after_an_action_with_the_action_in_the_journal()
    {
        await StartHeadsUpHandAsync();
        var saves = _store.SaveLog.Count;
        _clock.Advance(TimeSpan.FromSeconds(3));

        Assert.True((await _tables.ActAsync(Ann, "call")).Ok);

        Assert.True(_store.SaveLog.Count > saves);
        Assert.Equal(_clock.GetUtcNow(), _store.Games[Key].UpdatedAt);
        Assert.Equal([new PokerMove(PokerMoveKind.Act, 0, HoldemActionKind.Call)], SavedPoker().Hand!.Moves);
        Assert.Equal(new ParticipantSnapshot(0, Ann, 10), Saved().Hand!.Participants[0]);
    }

    [Fact]
    public async Task The_stored_bytes_are_protected_and_other_keys_cannot_read_them()
    {
        await StartHeadsUpHandAsync("MarkerNameXyz123");
        var bytes = _store.Games[Key].State;

        // Long words that the unprotected JSON of the same table holds, so a hit in random ciphertext is out of the question.
        var plain = JsonSerializer.Serialize(Saved());
        var markers = new[] { "MarkerNameXyz123", "Participants", "StandUpAfterHand", "MissedTurns", "HandNumber" };
        var text = Encoding.Latin1.GetString(bytes);
        foreach (var word in markers)
        {
            Assert.Contains(word, plain);
            Assert.DoesNotContain(word, text);
        }

        Assert.Throws<SavedGameException>(() => new GameSaves(_store, new EphemeralDataProtectionProvider()).Read<TableSnapshot>(bytes));
        Assert.Throws<SavedGameException>(() => _saves.Read<TableSnapshot>([1, 2, 3]));
        Assert.Equal(1, Saved().Id);
    }

    [Fact]
    public async Task A_closed_table_deletes_its_row()
    {
        await _tables.CreateAsync(Ann, "Ann", TableGameKind.Poker, 10);
        await _tables.SitAsync(Bob, "Bob", 1, null);
        Assert.True(_store.Games.ContainsKey(Key));

        await _tables.LeaveAsync(Ann);
        Assert.True(_store.Games.ContainsKey(Key));

        await _tables.LeaveAsync(Bob);
        Assert.Empty(_store.Games);
    }

    [Fact]
    public async Task A_failed_save_is_logged_once_and_the_next_change_writes_the_whole_table()
    {
        await StartHeadsUpHandAsync();
        _store.FailSaves = true;

        Assert.True((await _tables.ActAsync(Ann, "call")).Ok);
        Assert.True((await _tables.ActAsync(Bob, "check")).Ok);

        Assert.Single(_logging.Lines, l => l.Severity == ExtendedLogSeverity.Error && l.Message.StartsWith("WebPoker: ERROR saving table 1"));
        Assert.Empty(SavedPoker().Hand!.Moves);

        _store.FailSaves = false;
        await _tables.LeaveAsync(Bob);

        Assert.Equal(
            [new PokerMove(PokerMoveKind.Act, 0, HoldemActionKind.Call), new PokerMove(PokerMoveKind.Act, 1, HoldemActionKind.Check), new PokerMove(PokerMoveKind.Forfeit, 1)],
            SavedPoker().Hand!.Moves);
        Assert.Contains(_logging.Lines, l => l.Message == "WebPoker: table 1 is saved again");
    }

    [Fact]
    public async Task A_finished_hand_is_saved_before_anyone_is_paid()
    {
        await StartHeadsUpHandAsync();

        Assert.True((await _tables.ActAsync(Ann, "fold")).Ok);

        // The save of the finished hand saw both bets still in play; the one after the payment saw none.
        var finished = _saves.Read<TableSnapshot>(_store.SaveLog[^2].State);
        Assert.Equal((true, false), (finished.Hand!.Finished, finished.Hand.Settled));
        Assert.Equal(2, _store.SaveLog[^2].StakesInPlay);
        var settled = _saves.Read<TableSnapshot>(_store.SaveLog[^1].State);
        Assert.Equal((true, true), (settled.Hand!.Finished, settled.Hand.Settled));
        Assert.Equal(0, _store.SaveLog[^1].StakesInPlay);
        Assert.Equal((995, 1005), (BalanceOf(Ann), BalanceOf(Bob)));
    }

    [Fact]
    public async Task When_the_finished_hand_cannot_be_saved_nobody_is_paid_and_the_next_tick_retries_once_the_store_is_back()
    {
        await StartHeadsUpHandAsync();
        _decks.Enqueue(HoldemTestKit.Deck(1, 2, null, "2h 7s 9h Js 3d"));
        _store.FailSaves = true;

        Assert.True((await _tables.ActAsync(Ann, "fold")).Ok);

        Assert.Equal((995, 990), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Empty(GameTransactions);
        Assert.Equal(2, _store.Stakes.Count);

        // Still failing: no payment, and no new hand is dealt before this one is settled.
        for (var second = 0; second < 12; second++)
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            await _tables.TickAsync();
        }

        Assert.Equal((995, 990), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Empty(GameTransactions);
        Assert.False((await _tables.GetSeatedViewAsync(Ann))!.HandRunning);
        Assert.Equal(1, Saved().HandNumber);
        Assert.Equal(1, _logging.Lines.Count(l => l.Message.StartsWith("WebPoker: ERROR saving table 1")));

        _store.FailSaves = false;
        _clock.Advance(TimeSpan.FromSeconds(1));
        await _tables.TickAsync();

        Assert.Equal((995, 1005), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Equal(2, GameTransactions.Count);
        Assert.Empty(_store.Stakes);
        Assert.True(Saved().Hand!.Settled);

        // Paid once: more ticks pay nothing more, and the next hand is dealt after the usual pause.
        _clock.Advance(TableRules.BetweenHands);
        await _tables.TickAsync();
        await _tables.TickAsync();

        Assert.Equal(2, GameTransactions.Count);
        Assert.Equal(2, Saved().HandNumber);
    }

    [Fact]
    public async Task A_table_whose_last_player_left_before_the_save_failed_stays_open_until_the_hand_is_paid()
    {
        await StartHeadsUpHandAsync();
        _store.FailSaves = true;

        await _tables.LeaveAsync(Ann);
        await _tables.LeaveAsync(Bob);

        Assert.Single(_tables.List());
        Assert.Empty(GameTransactions);

        _store.FailSaves = false;
        await _tables.TickAsync();

        Assert.Empty(_tables.List());
        Assert.Empty(_store.Games);
        Assert.Empty(_store.Stakes);
        Assert.Equal(2, GameTransactions.Count);
    }

    [Fact]
    public async Task A_failed_delete_of_a_closed_tables_row_is_retried_on_each_tick_until_it_works()
    {
        await _tables.CreateAsync(Ann, "Ann", TableGameKind.Poker, 10);
        await _tables.SitAsync(Bob, "Bob", 1, null);
        _store.FailDeletes = true;

        await _tables.LeaveAsync(Ann);
        await _tables.LeaveAsync(Bob);

        Assert.Empty(_tables.List());
        Assert.True(_store.Games.ContainsKey(Key));
        await _tables.TickAsync();
        Assert.True(_store.Games.ContainsKey(Key));

        _store.FailDeletes = false;
        await _tables.TickAsync();

        Assert.Empty(_store.Games);
        Assert.Equal(1, _logging.Lines.Count(l => l.Message.StartsWith("WebPoker: ERROR saving table 1")));
    }

    [Fact]
    public async Task While_saves_fail_an_unpaid_hand_costs_one_save_attempt_and_no_push_per_tick()
    {
        await StartHeadsUpHandAsync();
        _store.FailSaves = true;
        Assert.True((await _tables.ActAsync(Ann, "fold")).Ok);
        var attempts = _store.SaveAttempts;
        var pushes = _notifier.Updates;

        for (var tick = 1; tick <= 3; tick++)
        {
            _clock.Advance(TimeSpan.FromSeconds(1));
            await _tables.TickAsync();

            Assert.Equal(attempts + tick, _store.SaveAttempts);
        }

        Assert.Equal(pushes, _notifier.Updates);
    }

    [Fact]
    public async Task A_stop_with_an_unpaid_finished_hand_keeps_its_bets_in_play_and_its_finished_save()
    {
        await StartHeadsUpHandAsync();
        _store.FailSaves = true;
        Assert.True((await _tables.ActAsync(Ann, "fold")).Ok);
        _store.FailSaves = false;

        await _tables.StopAsync();

        // The stop's own save wrote the finished hand, nobody was paid, and the next start pays it.
        Assert.True(Saved().Hand is { Finished: true, Settled: false });
        Assert.Equal(2, _store.Stakes.Count);
        Assert.Empty(GameTransactions);
        Assert.Equal(1, Assert.Single(_tables.List()).Id);
    }

    [Fact]
    public async Task A_stop_that_cannot_save_says_so_and_keeps_the_last_saved_state()
    {
        await StartHeadsUpHandAsync();
        _store.FailSaves = true;

        await _tables.StopAsync();

        Assert.Contains(_logging.Lines, l => l.Severity == ExtendedLogSeverity.Error && l.Message.Contains("table 1 could not be saved at the stop"));
        Assert.True(_store.Games.ContainsKey(Key));
        Assert.Equal(2, _store.Stakes.Count);
    }

    [Fact]
    public async Task A_graceful_stop_keeps_the_running_hand_and_its_row()
    {
        await StartHeadsUpHandAsync();
        Assert.True(_store.Games.ContainsKey(Key));

        await _tables.StopAsync();

        Assert.True(Saved().Hand is { Finished: false });
        Assert.Equal(2, _store.Stakes.Count);
        Assert.Equal((995, 990), (BalanceOf(Ann), BalanceOf(Bob)));
    }

    [Fact]
    public async Task Missed_turns_and_the_stand_up_flag_are_saved()
    {
        await StartHeadsUpHandAsync();
        _decks.Enqueue(HoldemTestKit.Deck(1, 2, null, "2h 7s 9h Js 3d"));

        // Hand 1: Ann lets her turn run out and folds.
        _clock.Advance(TableRules.TurnTime);
        await _tables.TickAsync();
        Assert.Equal(new SeatSnapshot(0, Ann, "Ann", 1, false), Saved().Seats[0]);

        // Hand 2: Bob (small blind) calls, then Ann misses the big blind's option too.
        _clock.Advance(TableRules.BetweenHands);
        await _tables.TickAsync();
        Assert.True((await _tables.ActAsync(Bob, "call")).Ok);
        _clock.Advance(TableRules.TurnTime);
        await _tables.TickAsync();

        Assert.Equal(new SeatSnapshot(0, Ann, "Ann", 2, true), Saved().Seats[0]);
        Assert.Equal(new SeatSnapshot(1, Bob, "Bob", 0, false), Saved().Seats[1]);
    }

    [Fact]
    public async Task A_deal_cancelled_by_a_failed_blind_saves_the_settled_hand_with_no_game_hand()
    {
        await StartHeadsUpHandAsync();
        Assert.True((await _tables.ActAsync(Ann, "fold")).Ok);

        // The next deal cannot take a blind and only one player is left to deal: the game drops its hand, the table keeps the last one.
        _store.FailDebits = true;
        _clock.Advance(TableRules.BetweenHands);
        await _tables.TickAsync();
        _store.FailDebits = false;
        await _tables.LeaveAsync(Bob);

        var table = Saved();
        Assert.Equal((1, true, true), (table.Hand!.Number, table.Hand.Finished, table.Hand.Settled));
        Assert.Equal(1, table.HandNumber);
        var game = Assert.IsType<PokerGameSnapshot>(table.Game);
        Assert.Null(game.Hand);
        Assert.Equal(0, game.Button);
        Assert.Equal(new SeatSnapshot(0, Ann, "Ann", 0, false), Assert.Single(table.Seats));
    }

    private sealed class CountingNotifier : ITableNotifier
    {
        public Task TablesChangedAsync(IReadOnlyList<TableSummary> tables) => Task.CompletedTask;

        public int Updates { get; private set; }

        public Task TableUpdatedAsync(int tableId, IReadOnlyDictionary<ulong, TableView?> views)
        {
            Updates++;
            return Task.CompletedTask;
        }
    }
}
