using CasinoWeb.Data;
using CasinoWeb.Games.Rps;
using CasinoWeb.Tables;

namespace CasinoWeb.Tests.Tables;

/// <summary>
/// Rock Paper Scissors tables over a fake balance and a fake clock (AC9 to AC13). Ann sits at seat 0 and Bob at seat 1 of a table
/// with a bet of 10; the first hand is chosen first by seat 0, the next by seat 1, and so on.
/// </summary>
public sealed class RpsTableTests
{
    private const ulong Ann = 1;
    private const ulong Bob = 2;
    private const ulong Cid = 3;
    private const long Start = SharedStorage.Start;
    private const long Bet = 10;
    private const string Key = "rps:1";

    private readonly SharedStorage _s = new();

    private long BalanceOf(ulong user) => _s.BalanceOf(user);

    private List<Stake> Bets() => [.. _s.Store.Stakes.OrderBy(s => s.Game, StringComparer.Ordinal).ThenBy(s => s.UserId, StringComparer.Ordinal)];

    private TableSnapshot Saved(Casino run) => run.Saves.Read<TableSnapshot>(_s.Store.Games[Key].State);

    private static RpsTableHandView Hand(TableView view) => (RpsTableHandView)view.Hand!;

    private static RpsSeatView SeatOf(TableView view, int seat) => Hand(view).Seats.Single(s => s.Seat == seat);

    /// <summary>Ann opens a table of 10, Bob sits next to her and the first hand is dealt.</summary>
    private async Task<Casino> TwoPlayAsync()
    {
        var run = await _s.StartAsync();
        Assert.True((await run.Tables.CreateAsync(Ann, "Ann", TableGameKind.RockPaperScissors, Bet)).Ok);
        Assert.True((await run.Tables.SitAsync(Bob, "Bob", 1, null)).Ok);
        await run.Tables.TickAsync();
        Assert.True((await run.ViewOf(Ann)).HandRunning);
        return run;
    }

    private async Task TickAfterAsync(Casino run, TimeSpan by)
    {
        _s.Clock.Advance(by);
        await run.Tables.TickAsync();
    }

    private static async Task ConnectAsync(Casino run, params ulong[] users)
    {
        foreach (var user in users)
        {
            await run.Tables.UserConnectedAsync(user);
        }
    }

    private static Task<TableResult> ChooseAsync(Casino run, ulong user, string choice) =>
        run.Tables.ActAsync(user, choice, game: TableGameKind.RockPaperScissors);

    /// <summary>Ann chooses first, then Bob: the first hand's order.</summary>
    private static async Task PlayAsync(Casino run, string ann, string bob)
    {
        Assert.True((await ChooseAsync(run, Ann, ann)).Ok);
        Assert.True((await ChooseAsync(run, Bob, bob)).Ok);
    }

    #region The table and its hand (AC9, AC11)

    [Fact]
    public async Task A_table_takes_one_of_the_three_bets_and_seats_two()
    {
        var run = await _s.StartAsync();

        foreach (var bet in new long[] { 10, 50, 250 })
        {
            Assert.True((await run.Tables.CreateAsync((ulong)(100 + bet), "X", TableGameKind.RockPaperScissors, bet)).Ok);
        }

        Assert.Equal(TableStatus.BadStakes, (await run.Tables.CreateAsync(Ann, "Ann", TableGameKind.RockPaperScissors, 7)).Status);
        Assert.Equal([TableGameKind.RockPaperScissors], run.Tables.List().Select(t => t.Kind).Distinct());
        Assert.All(run.Tables.List(), t => Assert.Equal(2, t.MaxSeats));
        Assert.Equal([new TableStakes(0, 10), new TableStakes(0, 50), new TableStakes(0, 250)], run.Tables.List().Select(t => t.Stakes));

        Assert.True((await run.Tables.SitAsync(Ann, "Ann", 1, null)).Ok);
        Assert.Equal(TableStatus.TableFull, (await run.Tables.SitAsync(Bob, "Bob", 1, null)).Status);
        Assert.Equal(TableStatus.AlreadySeated, (await run.Tables.SitAsync(Ann, "Ann", 2, null)).Status);
    }

    [Fact]
    public async Task A_hand_takes_the_bet_from_both_players_under_the_tables_own_key_and_the_first_seat_chooses()
    {
        var run = await TwoPlayAsync();

        Assert.Equal((Start - Bet, Start - Bet), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Equal([new Stake("rps:1:1", "1", Bet), new Stake("rps:1:1", "2", Bet)], Bets());
        Assert.Contains(_s.Logging.Lines, l => l.Message == "WebRps: took 10 tokens from user 1, table 1, hand 1");
        Assert.Contains(_s.Logging.Lines, l => l.Message == "WebRps: took 10 tokens from user 2, table 1, hand 1");
        var (ann, bob) = (await run.ViewOf(Ann), await run.ViewOf(Bob));
        Assert.Equal(0, ann.TurnSeat);
        Assert.Equal(["rock", "paper", "scissors"], Hand(ann).Options!.Select(RpsTableGame.Word));
        Assert.Null(Hand(bob).Options);
        Assert.Equal(0, Hand(ann).FirstSeat);
    }

    [Fact]
    public async Task No_hand_is_dealt_until_both_players_are_back_and_can_cover_the_bet()
    {
        var run = await _s.StartAsync();
        await run.Tables.CreateAsync(Ann, "Ann", TableGameKind.RockPaperScissors, Bet);

        await run.Tables.TickAsync();
        Assert.False((await run.ViewOf(Ann)).HandRunning);

        await run.Tables.SitAsync(Bob, "Bob", 1, null);
        await ConnectAsync(run, Ann, Bob);
        await run.Tables.UserDisconnectedAsync(Bob);
        await run.Tables.TickAsync();
        Assert.False((await run.ViewOf(Ann)).HandRunning);

        await ConnectAsync(run, Bob);
        _s.Database.Repo.Users["2"].Tokens = Bet - 1;
        await run.Tables.TickAsync();
        Assert.False((await run.ViewOf(Ann)).HandRunning);
        Assert.Empty(Bets());
        Assert.Equal((Start, Bet - 1), (BalanceOf(Ann), BalanceOf(Bob)));

        _s.Database.Repo.Users["2"].Tokens = Bet;
        await run.Tables.TickAsync();
        Assert.True((await run.ViewOf(Ann)).HandRunning);
    }

    [Fact]
    public async Task A_win_credits_both_bets_in_one_game_transaction_each()
    {
        var run = await TwoPlayAsync();

        await PlayAsync(run, "rock", "scissors");

        var done = await run.ViewOf(Ann);
        Assert.False(done.HandRunning);
        Assert.True(Hand(done).Finished);
        Assert.Equal((RpsOutcome.Win, 2 * Bet), (SeatOf(done, 0).Outcome!.Value, SeatOf(done, 0).Credited));
        Assert.Equal((RpsOutcome.Loss, 0L), (SeatOf(done, 1).Outcome!.Value, SeatOf(done, 1).Credited));
        Assert.Equal((Start + Bet, Start - Bet), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Equal([Bet, -Bet], _s.GameTransactions.Select(t => t.Amount));
        Assert.All(_s.GameTransactions, t => Assert.Equal("Rock Paper Scissors", t.Details!["game"]));
        Assert.Empty(Bets());
        Assert.Contains(_s.Logging.Lines, l => l.Message == "WebRps: settled table 1, hand 1 of user 1: staked 10, credited 20, result 10");
        Assert.Contains(_s.Logging.Lines, l => l.Message == "WebRps: settled table 1, hand 1 of user 2: staked 10, credited 0, result -10");
    }

    [Fact]
    public async Task A_tie_gives_each_player_the_bet_back()
    {
        var run = await TwoPlayAsync();

        await PlayAsync(run, "paper", "paper");

        Assert.Equal((Start, Start), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Equal([0, 0], _s.GameTransactions.Select(t => t.Amount));
        Assert.Empty(Bets());
        Assert.All(Hand(await run.ViewOf(Bob)).Seats, s => Assert.Equal((RpsOutcome.Tie, Bet), (s.Outcome!.Value, s.Credited)));
    }

    [Theory]
    [InlineData("rock", "paper", 1)]
    [InlineData("paper", "scissors", 1)]
    [InlineData("scissors", "rock", 1)]
    [InlineData("scissors", "paper", 0)]
    public async Task Paper_covers_rock_scissors_cut_paper_and_rock_breaks_scissors(string ann, string bob, int winner)
    {
        var run = await TwoPlayAsync();

        await PlayAsync(run, ann, bob);

        var done = await run.ViewOf(Ann);
        Assert.Equal(RpsOutcome.Win, SeatOf(done, winner).Outcome);
        Assert.Equal(RpsOutcome.Loss, SeatOf(done, 1 - winner).Outcome);
    }

    [Fact]
    public async Task The_first_chooser_alternates_each_hand()
    {
        var run = await TwoPlayAsync();
        Assert.Equal(0, Hand(await run.ViewOf(Ann)).FirstSeat);
        await PlayAsync(run, "rock", "rock");

        await TickAfterAsync(run, TableRules.BetweenHands);
        var second = await run.ViewOf(Ann);
        Assert.Equal((1, 1), (Hand(second).FirstSeat, second.TurnSeat));
        Assert.Equal(TableRefusal.NotYourTurn, (await ChooseAsync(run, Ann, "rock")).Refusal);
        Assert.True((await ChooseAsync(run, Bob, "rock")).Ok);
        Assert.True((await ChooseAsync(run, Ann, "rock")).Ok);

        await TickAfterAsync(run, TableRules.BetweenHands);
        Assert.Equal(0, Hand(await run.ViewOf(Ann)).FirstSeat);
        Assert.Equal([new Stake("rps:1:3", "1", Bet), new Stake("rps:1:3", "2", Bet)], Bets());
    }

    [Fact]
    public async Task A_choice_is_in_no_view_and_no_log_line_until_both_have_chosen()
    {
        var run = await TwoPlayAsync();
        Assert.True((await run.Tables.WatchAsync(Cid, 1)).Ok);

        Assert.True((await ChooseAsync(run, Ann, "rock")).Ok);

        var views = new[] { await run.ViewOf(Ann), await run.ViewOf(Bob), (await run.Tables.WatchAsync(Cid, 1)).View! };
        foreach (var view in views)
        {
            Assert.True(SeatOf(view, 0).Chosen);
            Assert.False(SeatOf(view, 1).Chosen);
            Assert.All(Hand(view).Seats, s => Assert.Null(s.Choice));
            Assert.False(Hand(view).Finished);
        }

        Assert.Equal(1, (await run.ViewOf(Bob)).TurnSeat);
        Assert.Equal(3, Hand(await run.ViewOf(Bob)).Options!.Count);
        Assert.Null(Hand(await run.ViewOf(Ann)).Options);

        Assert.True((await ChooseAsync(run, Bob, "scissors")).Ok);

        foreach (var view in new[] { await run.ViewOf(Ann), await run.ViewOf(Bob), (await run.Tables.WatchAsync(Cid, 1)).View! })
        {
            Assert.Equal([RpsChoice.Rock, RpsChoice.Scissors], Hand(view).Seats.Select(s => s.Choice!.Value));
        }

        // Every push the table made while the hand ran: a choice appears only in the one that ends it (AC12).
        foreach (var (_, pushed) in run.Notifier.Updates)
        {
            foreach (var view in pushed.Values.Where(v => v?.Hand is RpsTableHandView))
            {
                var hand = Hand(view!);
                Assert.True(hand.Finished || hand.Seats.All(s => s.Choice is null));
            }
        }

        Assert.DoesNotContain(_s.Logging.Lines, l => new[] { "rock", "paper", "scissors" }.Any(word => l.Message.Contains(word, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task A_choice_out_of_turn_a_wrong_word_and_the_tables_timeout_word_are_refused()
    {
        var run = await TwoPlayAsync();

        Assert.Equal(TableRefusal.NotYourTurn, (await ChooseAsync(run, Bob, "rock")).Refusal);
        Assert.Equal(TableRefusal.NotAllowed, (await ChooseAsync(run, Ann, "lizard")).Refusal);
        Assert.Equal(TableRefusal.NotAllowed, (await ChooseAsync(run, Ann, "fold")).Refusal);
        Assert.Equal(TableRefusal.NotAllowed, (await ChooseAsync(run, Ann, RpsTableGame.TimeoutWord)).Refusal);

        Assert.True((await run.ViewOf(Ann)).HandRunning);
        Assert.False(SeatOf(await run.ViewOf(Ann), 0).Chosen);
        Assert.True((await ChooseAsync(run, Ann, "Rock")).Ok);
    }

    [Fact]
    public async Task A_choice_after_the_hand_is_over_is_refused()
    {
        var run = await TwoPlayAsync();
        await PlayAsync(run, "rock", "paper");

        var late = await ChooseAsync(run, Ann, "rock");

        Assert.Equal((TableStatus.Refused, TableRefusal.HandOver), (late.Status, late.Refusal));
    }

    [Fact]
    public async Task An_action_for_another_games_table_is_refused()
    {
        var run = await TwoPlayAsync();

        var poker = await run.Tables.ActAsync(Ann, "rock");
        var blackjack = await run.Tables.ActAsync(Ann, "rock", game: TableGameKind.Blackjack);

        Assert.Equal((TableStatus.Refused, TableRefusal.NotAllowed), (poker.Status, poker.Refusal));
        Assert.Equal((TableStatus.Refused, TableRefusal.NotAllowed), (blackjack.Status, blackjack.Refusal));
        Assert.False(SeatOf(await run.ViewOf(Ann), 0).Chosen);
    }

    #endregion

    #region Timeouts and leaving

    [Fact]
    public async Task A_first_chooser_who_lets_the_turn_run_out_loses_and_the_other_is_credited_both_bets()
    {
        var run = await TwoPlayAsync();

        await TickAfterAsync(run, TableRules.TurnTime);

        var view = await run.ViewOf(Bob);
        Assert.False(view.HandRunning);
        Assert.Equal((true, RpsOutcome.Loss), (SeatOf(view, 0).Forfeited, SeatOf(view, 0).Outcome!.Value));
        Assert.Equal((false, RpsOutcome.Win), (SeatOf(view, 1).Forfeited, SeatOf(view, 1).Outcome!.Value));
        Assert.All(Hand(view).Seats, s => Assert.Null(s.Choice));
        Assert.Equal((Start - Bet, Start + Bet), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Equal([-Bet, Bet], _s.GameTransactions.Select(t => t.Amount));
        Assert.Empty(Bets());
    }

    [Fact]
    public async Task A_second_chooser_who_lets_the_turn_run_out_loses_even_with_the_better_hand_waiting()
    {
        var run = await TwoPlayAsync();
        Assert.True((await ChooseAsync(run, Ann, "rock")).Ok);

        await TickAfterAsync(run, TableRules.TurnTime);

        var view = await run.ViewOf(Ann);
        Assert.False(view.HandRunning);
        Assert.Equal(RpsOutcome.Win, SeatOf(view, 0).Outcome);
        // Ann's choice stays hidden: Bob never chose, so the hand never showed one.
        Assert.All(Hand(view).Seats, s => Assert.Null(s.Choice));
        Assert.Equal((Start + Bet, Start - Bet), (BalanceOf(Ann), BalanceOf(Bob)));
    }

    [Fact]
    public async Task A_player_who_leaves_loses_the_hand_whether_or_not_they_chose()
    {
        var run = await TwoPlayAsync();
        Assert.True((await ChooseAsync(run, Ann, "scissors")).Ok);

        Assert.True((await run.Tables.LeaveAsync(Ann)).Ok);

        Assert.Null(await run.Tables.GetSeatedViewAsync(Ann));
        var view = await run.ViewOf(Bob);
        Assert.False(view.HandRunning);
        Assert.Equal(RpsOutcome.Win, SeatOf(view, 1).Outcome);
        Assert.Equal((Start - Bet, Start + Bet), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Equal(2, _s.GameTransactions.Count);
        Assert.Empty(Bets());
    }

    [Fact]
    public async Task A_player_who_leaves_while_waiting_for_the_other_to_choose_loses()
    {
        var run = await TwoPlayAsync();

        Assert.True((await run.Tables.LeaveAsync(Bob)).Ok);

        Assert.Equal((Start + Bet, Start - Bet), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.False((await run.ViewOf(Ann)).HandRunning);
    }

    [Fact]
    public async Task The_next_hand_is_dealt_five_seconds_after_the_last_one()
    {
        var run = await TwoPlayAsync();
        await PlayAsync(run, "rock", "paper");

        await TickAfterAsync(run, TableRules.BetweenHands - TimeSpan.FromSeconds(1));
        Assert.False((await run.ViewOf(Ann)).HandRunning);
        await TickAfterAsync(run, TimeSpan.FromSeconds(1));

        Assert.True((await run.ViewOf(Ann)).HandRunning);
        // Ann lost the first hand and both put in the bet of the second.
        Assert.Equal((Start - 2 * Bet, Start), (BalanceOf(Ann), BalanceOf(Bob)));
    }

    #endregion

    #region AI seats

    [Fact]
    public async Task An_ai_seat_chooses_at_random_on_its_turn_and_pays_nothing()
    {
        var run = await _s.StartAsync();
        await run.Tables.CreateAsync(Ann, "Ann", TableGameKind.RockPaperScissors, Bet);
        await run.Tables.AddAiAsync(Ann);
        _s.RpsAiChoices.Enqueue(RpsChoice.Scissors);
        await run.Tables.TickAsync();
        Assert.Equal([new Stake("rps:1:1", "1", Bet)], Bets());

        Assert.True((await ChooseAsync(run, Ann, "rock")).Ok);
        Assert.Equal(1, (await run.ViewOf(Ann)).TurnSeat);
        await run.Tables.TickAsync();

        var done = await run.ViewOf(Ann);
        Assert.False(done.HandRunning);
        Assert.Equal([RpsChoice.Rock, RpsChoice.Scissors], Hand(done).Seats.Select(s => s.Choice!.Value));
        Assert.Equal(Start + Bet, BalanceOf(Ann));
        Assert.Equal(Bet, Assert.Single(_s.GameTransactions).Amount);
        Assert.Empty(Bets());
    }

    [Fact]
    public async Task An_ai_seat_that_chooses_first_in_the_second_hand_does_so_on_the_next_tick()
    {
        var run = await _s.StartAsync();
        await run.Tables.CreateAsync(Ann, "Ann", TableGameKind.RockPaperScissors, Bet);
        await run.Tables.AddAiAsync(Ann);
        _s.RpsAiChoices.Enqueue(RpsChoice.Paper);
        _s.RpsAiChoices.Enqueue(RpsChoice.Paper);
        await run.Tables.TickAsync();
        Assert.True((await ChooseAsync(run, Ann, "rock")).Ok);
        await run.Tables.TickAsync();
        await TickAfterAsync(run, TableRules.BetweenHands);

        Assert.Equal(1, (await run.ViewOf(Ann)).TurnSeat);
        await run.Tables.TickAsync();

        Assert.Equal(0, (await run.ViewOf(Ann)).TurnSeat);
        Assert.True(SeatOf(await run.ViewOf(Ann), 1).Chosen);
        Assert.Null(SeatOf(await run.ViewOf(Ann), 1).Choice);
    }

    [Fact]
    public async Task When_the_last_human_leaves_a_hand_against_an_ai_seat_they_lose_it_and_the_table_closes()
    {
        var run = await _s.StartAsync();
        await run.Tables.CreateAsync(Ann, "Ann", TableGameKind.RockPaperScissors, Bet);
        await run.Tables.AddAiAsync(Ann);
        await run.Tables.TickAsync();

        Assert.True((await run.Tables.LeaveAsync(Ann)).Ok);

        Assert.Empty(run.Tables.List());
        Assert.Equal(Start - Bet, BalanceOf(Ann));
        Assert.Equal(-Bet, Assert.Single(_s.GameTransactions).Amount);
        Assert.Empty(Bets());
    }

    #endregion

    #region Over a restart (AC13)

    [Fact]
    public async Task A_restart_mid_hand_brings_back_the_first_choice_hidden_and_the_hand_plays_on_to_the_same_payout()
    {
        var run = await TwoPlayAsync();
        Assert.True((await ChooseAsync(run, Ann, "rock")).Ok);
        var (ann, bob) = (await run.ViewOf(Ann), await run.ViewOf(Bob));
        var balances = (BalanceOf(Ann), BalanceOf(Bob));
        var bets = Bets();
        var transactions = _s.Database.Repo.Transactions.Count;

        var again = await _s.StartAsync();

        var (annAfter, bobAfter) = (await again.ViewOf(Ann), await again.ViewOf(Bob));
        Assert.Equal(Show(ann), Show(annAfter));
        Assert.Equal(Show(bob), Show(bobAfter));
        Assert.All(Hand(bobAfter).Seats, s => Assert.Null(s.Choice));
        Assert.Equal((ann.HandRunning, ann.TurnSeat, ann.MySeat), (annAfter.HandRunning, annAfter.TurnSeat, annAfter.MySeat));
        Assert.Equal(balances, (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Equal(bets, Bets());
        Assert.Equal(transactions, _s.Database.Repo.Transactions.Count);

        await ConnectAsync(again, Ann, Bob);
        Assert.True((await ChooseAsync(again, Bob, "scissors")).Ok);
        Assert.False((await again.ViewOf(Ann)).HandRunning);
        Assert.Equal((Start + Bet, Start - Bet), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Equal(2, _s.GameTransactions.Count);
        Assert.Empty(Bets());
    }

    [Fact]
    public async Task A_restart_keeps_the_first_chooser_turn_so_the_next_hand_starts_with_the_other_seat()
    {
        var run = await TwoPlayAsync();
        await PlayAsync(run, "rock", "rock");

        var again = await _s.StartAsync();
        await ConnectAsync(again, Ann, Bob);
        await TickAfterAsync(again, TableRules.BetweenHands);

        Assert.Equal(1, Hand(await again.ViewOf(Ann)).FirstSeat);
    }

    [Fact]
    public async Task A_finished_hand_nobody_was_paid_for_is_paid_by_the_restore()
    {
        var run = await TwoPlayAsync();
        Assert.True((await ChooseAsync(run, Ann, "rock")).Ok);
        _s.Store.FailSettleFor.Add("1");
        _s.Store.BeforeSettle = () => _s.Store.FailSaves = true;
        Assert.True((await ChooseAsync(run, Bob, "scissors")).Ok);
        _s.Store.FailSettleFor.Clear();
        _s.Store.BeforeSettle = null;
        _s.Store.FailSaves = false;
        Assert.Equal(Start - Bet, BalanceOf(Ann));

        await _s.StartAsync();

        Assert.Equal((Start + Bet, Start - Bet), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Empty(Bets());
        Assert.Equal([-Bet, Bet], _s.GameTransactions.Select(t => t.Amount).Order());
    }

    [Fact]
    public async Task A_player_who_left_is_lost_across_a_restart_that_cut_the_settlement()
    {
        var run = await TwoPlayAsync();
        _s.Store.FailSettleFor.Add("2");
        _s.Store.BeforeSettle = () => _s.Store.FailSaves = true;
        Assert.True((await run.Tables.LeaveAsync(Bob)).Ok);
        _s.Store.FailSettleFor.Clear();
        _s.Store.BeforeSettle = null;
        _s.Store.FailSaves = false;

        var again = await _s.StartAsync();

        Assert.Equal((Start + Bet, Start - Bet), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Empty(Bets());
        Assert.Null(await again.Tables.GetSeatedViewAsync(Bob));
    }

    [Fact]
    public async Task A_bet_that_moved_on_without_the_game_cancels_the_restored_hand_and_gives_the_rest_back()
    {
        await TwoPlayAsync();
        Assert.Equal(10, await _s.Store.GiveBackAsync("1", "rps:1:1"));

        var again = await _s.StartAsync();

        Assert.False((await again.ViewOf(Ann)).HandRunning);
        Assert.Empty(Bets());
        Assert.Equal(Start, BalanceOf(Bob));
        Assert.Contains(_s.Logging.Lines, l => l.Message.Contains("cancelled at the restore"));
    }

    [Fact]
    public async Task A_saved_hand_that_cannot_be_replayed_is_dropped_and_its_bets_given_back()
    {
        var run = await TwoPlayAsync();
        var saved = Saved(run);
        var record = ((RpsGameSnapshot)saved.Game).Hand! with { Moves = [new RpsMove(RpsMoveKind.Choose, 1, RpsChoice.Rock)] };
        await run.Saves.SaveAsync(Key, saved with { Game = new RpsGameSnapshot(0, -1, record) }, _s.Clock.GetUtcNow());

        var again = await _s.StartAsync();

        Assert.Empty(again.Tables.List());
        Assert.Empty(Bets());
        Assert.Empty(_s.Store.Games);
        Assert.Equal((Start, Start), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Contains(_s.Logging.Lines, l => l.Message.Contains("dropped the saved game rps:1"));
    }

    [Fact]
    public async Task A_saved_hand_that_does_not_fit_the_table_is_dropped()
    {
        var run = await TwoPlayAsync();
        var saved = Saved(run);
        var record = ((RpsGameSnapshot)saved.Game).Hand! with { Bet = 50 };
        await run.Saves.SaveAsync(Key, saved with { Game = new RpsGameSnapshot(0, -1, record) }, _s.Clock.GetUtcNow());

        var again = await _s.StartAsync();

        Assert.Empty(again.Tables.List());
        Assert.Empty(Bets());
        Assert.Equal((Start, Start), (BalanceOf(Ann), BalanceOf(Bob)));
    }

    [Fact]
    public async Task The_save_holds_the_first_chooser_and_the_choices_and_the_table_comes_back_as_a_rock_paper_scissors_table()
    {
        var run = await TwoPlayAsync();
        Assert.True((await ChooseAsync(run, Ann, "paper")).Ok);

        var saved = Saved(run);

        Assert.Equal(TableGameKind.RockPaperScissors, saved.Kind);
        var game = Assert.IsType<RpsGameSnapshot>(saved.Game);
        Assert.Equal((0, Bet, 0), (game.Hand!.First, game.Hand.Bet, game.First));
        Assert.Equal([0, 1], game.Hand.Seats);
        Assert.Equal([new RpsMove(RpsMoveKind.Choose, 0, RpsChoice.Paper)], game.Hand.Moves);

        var again = await _s.StartAsync();
        var row = Assert.Single(again.Tables.List());
        Assert.Equal((TableGameKind.RockPaperScissors, new TableStakes(0, Bet), 2), (row.Kind, row.Stakes, row.SeatsTaken));
    }

    #endregion

    private static string Show(TableView view) => System.Text.Json.JsonSerializer.Serialize(
        new { view.Id, view.Stakes, Seats = view.Seats.Select(x => (x.Seat, x.Name)), view.HandRunning, Hand = Hand(view), view.TurnSeat, view.MySeat },
        new System.Text.Json.JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } });
}
