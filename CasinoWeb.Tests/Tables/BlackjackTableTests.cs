using CasinoWeb.Data;
using CasinoWeb.Tables;
using CasinoWeb.Tests.Poker;
using DiscordBot.Domain;

namespace CasinoWeb.Tests.Tables;

/// <summary>
/// Blackjack tables over a fake balance, a fake clock and fixed decks (AC10, AC12, AC13). Ann sits at seat 0 and Bob at seat 1
/// of a table with a bet of 10. A deck is dealt a card to each seat, then the dealer, twice (<see cref="Deck"/>); what is
/// drawn after that is the cards a hit, a double down or the dealer's hits take.
/// </summary>
public sealed class BlackjackTableTests
{
    private const ulong Ann = 1;
    private const ulong Bob = 2;
    private const ulong Cid = 3;
    private const long Start = SharedStorage.Start;
    private const long Bet = 10;
    private const string Key = "bjtable:1";

    private readonly SharedStorage _s = new();

    private long BalanceOf(ulong user) => _s.BalanceOf(user);

    private List<Stake> Bets() => [.. _s.Store.Stakes.OrderBy(s => s.Game, StringComparer.Ordinal).ThenBy(s => s.UserId, StringComparer.Ordinal)];

    private TableSnapshot Saved(Casino run) => run.Saves.Read<TableSnapshot>(_s.Store.Games[Key].State);

    /// <summary>Queues a hand: each player's two cards (like "Ts 9d"), the dealer's two, then the cards drawn after the deal.</summary>
    private void Rig(string[] players, string dealer, string draws = "")
    {
        var hands = players.Select(HoldemTestKit.Cards).ToList();
        var up = HoldemTestKit.Cards(dealer);
        var deck = new List<Card>();
        for (var round = 0; round < 2; round++)
        {
            deck.AddRange(hands.Select(h => h[round]));
            deck.Add(up[round]);
        }

        deck.AddRange(HoldemTestKit.Cards(draws));
        _s.BlackjackTableDecks.Enqueue([.. deck]);
    }

    private static BlackjackTableHandView Hand(TableView view) => (BlackjackTableHandView)view.Hand!;

    private static BlackjackSeatView SeatOf(TableView view, int seat) => Hand(view).Seats.Single(s => s.Seat == seat);

    /// <summary>Ann opens a table of 10, the first hand is dealt to her alone.</summary>
    private async Task<Casino> AlonePlaysAsync(string[] ann, string dealer, string draws = "")
    {
        var run = await _s.StartAsync();
        Rig(ann, dealer, draws);
        Assert.True((await run.Tables.CreateAsync(Ann, "Ann", TableGameKind.Blackjack, Bet)).Ok);
        await run.Tables.TickAsync();
        Assert.True((await run.ViewOf(Ann)).HandRunning);
        return run;
    }

    /// <summary>Ann and Bob at one table, the first hand dealt: Ann acts first.</summary>
    private async Task<Casino> TwoPlayAsync(string annCards, string bobCards, string dealer, string draws = "", Casino? existing = null)
    {
        var run = existing ?? await _s.StartAsync();
        Rig([annCards, bobCards], dealer, draws);
        if (existing is null)
        {
            Assert.True((await run.Tables.CreateAsync(Ann, "Ann", TableGameKind.Blackjack, Bet)).Ok);
            Assert.True((await run.Tables.SitAsync(Bob, "Bob", 1, null)).Ok);
        }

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

    private static Task<TableResult> ActAsync(Casino run, ulong user, string action) => run.Tables.ActAsync(user, action, game: TableGameKind.Blackjack);

    #region The table and its hand (AC9, AC10)

    [Fact]
    public async Task A_table_takes_one_of_the_three_bets_and_seats_six()
    {
        var run = await _s.StartAsync();

        foreach (var bet in new long[] { 10, 50, 250 })
        {
            Assert.True((await run.Tables.CreateAsync((ulong)(100 + bet), "X", TableGameKind.Blackjack, bet)).Ok);
        }

        Assert.Equal(TableStatus.BadStakes, (await run.Tables.CreateAsync(Ann, "Ann", TableGameKind.Blackjack, 7)).Status);
        Assert.Equal(TableStatus.BadStakes, (await run.Tables.CreateAsync(Ann, "Ann", TableGameKind.Blackjack, 2)).Status);
        Assert.Equal([TableGameKind.Blackjack], run.Tables.List().Select(t => t.Kind).Distinct());
        Assert.All(run.Tables.List(), t => Assert.Equal(6, t.MaxSeats));
        Assert.Equal([new TableStakes(0, 10), new TableStakes(0, 50), new TableStakes(0, 250)], run.Tables.List().Select(t => t.Stakes));
    }

    [Fact]
    public async Task A_lone_player_is_dealt_in_at_once_and_pays_the_bet_under_the_tables_own_key()
    {
        var run = await AlonePlaysAsync(["Ts 6d"], "9h 7c");

        Assert.Equal(Start - Bet, BalanceOf(Ann));
        Assert.Equal([new Stake("bjtable:1:1", "1", Bet)], Bets());
        Assert.Contains(_s.Logging.Lines, l => l.Message == "WebBlackjackTable: took 10 tokens from user 1, table 1, hand 1");
        var view = await run.ViewOf(Ann);
        Assert.Equal(0, view.TurnSeat);
        Assert.Equal(["hit", "stand", "doubleDown"], Hand(view).Options!.Select(BlackjackTableGame.ActionWord));
        Assert.Equal((16, Bet), (SeatOf(view, 0).Value, SeatOf(view, 0).Bet));
    }

    [Fact]
    public async Task The_dealers_second_card_is_not_in_the_view_of_a_player_or_a_watcher_until_the_dealer_plays()
    {
        var run = await TwoPlayAsync("Ts 6d", "9s 8d", "Th 7c", "Kd");
        Assert.True((await run.Tables.WatchAsync(Cid, 1)).Ok);

        var views = new[] { await run.ViewOf(Ann), await run.ViewOf(Bob), (await run.Tables.WatchAsync(Cid, 1)).View! };

        foreach (var view in views)
        {
            var dealer = Hand(view).Dealer;
            Assert.Equal([new Card(10, CardSuit.Hearts)], dealer);
            Assert.Equal(10, Hand(view).DealerValue);
            Assert.False(Hand(view).Finished);
        }

        Assert.True((await ActAsync(run, Ann, "stand")).Ok);
        Assert.Single(Hand(await run.ViewOf(Bob)).Dealer);
        Assert.True((await ActAsync(run, Bob, "stand")).Ok);

        Assert.True(Hand(await run.ViewOf(Ann)).Finished);
        Assert.Equal(2, Hand(await run.ViewOf(Ann)).Dealer.Count);
        Assert.Equal(2, Hand((await run.Tables.WatchAsync(Cid, 1)).View!).Dealer.Count);
    }

    [Fact]
    public async Task A_win_pays_twice_the_bet_in_one_game_transaction()
    {
        var run = await AlonePlaysAsync(["Ts 9d"], "Th 6c", "Kd");

        var result = await ActAsync(run, Ann, "stand");

        Assert.True(result.Ok);
        var seat = SeatOf(result.View!, 0);
        Assert.Equal((GamePlayerResult.Won, 2 * Bet), (seat.Result, seat.Credited));
        Assert.Equal(Start + Bet, BalanceOf(Ann));
        var transaction = Assert.Single(_s.GameTransactions);
        Assert.Equal((Bet, "Blackjack"), (transaction.Amount, transaction.Details!["game"]));
        Assert.Empty(Bets());
        Assert.Contains(_s.Logging.Lines, l => l.Message == "WebBlackjackTable: settled table 1, hand 1 of user 1: staked 10, credited 20, result 10");
    }

    [Fact]
    public async Task A_loss_pays_nothing_and_a_tie_gives_the_bet_back()
    {
        var run = await AlonePlaysAsync(["Ts 7d"], "Th 9c");
        Assert.True((await ActAsync(run, Ann, "stand")).Ok);
        Assert.Equal(Start - Bet, BalanceOf(Ann));
        Assert.Equal(-Bet, Assert.Single(_s.GameTransactions).Amount);

        Rig(["Ts 9d"], "Th 9c");
        await TickAfterAsync(run, TableRules.BetweenHands);
        Assert.True((await ActAsync(run, Ann, "stand")).Ok);

        Assert.Equal(Start - Bet, BalanceOf(Ann));
        Assert.Empty(Bets());
        Assert.Equal([-Bet, 0], _s.GameTransactions.Select(t => t.Amount));
        Assert.All(_s.GameTransactions, t => Assert.Equal("Blackjack", t.Details!["game"]));
        // The hole card is no secret once the hand is over, yet no line of the log carries a card (AC12).
        Assert.DoesNotContain(_s.Logging.Lines, l => new[] { "♥", "♦", "♣", "♠" }.Any(suit => l.Message.Contains(suit)));
    }

    [Fact]
    public async Task A_natural_on_the_deal_ends_the_hand_at_once_and_pays_one_to_one()
    {
        var run = await _s.StartAsync();
        Rig(["As Kd"], "Th 9c");
        Assert.True((await run.Tables.CreateAsync(Ann, "Ann", TableGameKind.Blackjack, Bet)).Ok);
        await run.Tables.TickAsync();

        var view = await run.ViewOf(Ann);

        Assert.False(view.HandRunning);
        Assert.True(Hand(view).Finished);
        Assert.Equal((Start + Bet, GamePlayerResult.Won), (BalanceOf(Ann), SeatOf(view, 0).Result));
        Assert.Equal(Bet, Assert.Single(_s.GameTransactions).Amount);
        Assert.Empty(Bets());
    }

    [Fact]
    public async Task A_double_down_takes_a_second_bet_first_and_the_hand_pays_on_both()
    {
        var run = await AlonePlaysAsync(["5s 6d"], "Th 7c", "Td");

        var result = await ActAsync(run, Ann, "doubleDown");

        Assert.True(result.Ok);
        var seat = SeatOf(result.View!, 0);
        Assert.Equal((2 * Bet, 4 * Bet, GamePlayerResult.Won), (seat.Bet, seat.Credited, seat.Result));
        Assert.Equal(Start + 2 * Bet, BalanceOf(Ann));
        Assert.Equal(2 * Bet, Assert.Single(_s.GameTransactions).Amount);
        Assert.Contains(_s.Logging.Lines, l => l.Message == "WebBlackjackTable: took 10 tokens from user 1, table 1, hand 1");
    }

    [Fact]
    public async Task A_double_down_the_balance_cannot_cover_is_refused_and_the_hand_goes_on()
    {
        var run = await AlonePlaysAsync(["5s 6d"], "Th 7c", "Td");
        _s.Database.Repo.Users["1"].Tokens = 5;

        var refused = await ActAsync(run, Ann, "doubleDown");

        Assert.Equal((TableStatus.Refused, TableRefusal.InsufficientBalance), (refused.Status, refused.Refusal));
        Assert.Equal((5, Bet), (BalanceOf(Ann), SeatOf(refused.View!, 0).Bet));
        Assert.True((await run.ViewOf(Ann)).HandRunning);
        Assert.True((await ActAsync(run, Ann, "stand")).Ok);
        Assert.Equal(5, BalanceOf(Ann));
    }

    [Fact]
    public async Task Players_act_once_per_round_in_seat_order_and_the_dealer_plays_after_the_last_one()
    {
        var run = await TwoPlayAsync("2s 3d", "4s 5d", "Th 7c", "Kd Qd 2h");

        Assert.Equal(TableRefusal.NotYourTurn, (await ActAsync(run, Bob, "hit")).Refusal);
        Assert.Equal(0, (await run.ViewOf(Ann)).TurnSeat);
        Assert.Equal(TableRefusal.NotAllowed, (await ActAsync(run, Ann, "fold")).Refusal);

        Assert.True((await ActAsync(run, Ann, "hit")).Ok);
        Assert.Equal(1, (await run.ViewOf(Ann)).TurnSeat);
        Assert.True((await ActAsync(run, Bob, "hit")).Ok);
        Assert.Equal(0, (await run.ViewOf(Ann)).TurnSeat);
        Assert.Equal([2, 3, 13], SeatOf(await run.ViewOf(Ann), 0).Cards.Select(c => c.Value));
        Assert.Equal([4, 5, 12], SeatOf(await run.ViewOf(Ann), 1).Cards.Select(c => c.Value));

        Assert.True((await ActAsync(run, Ann, "stand")).Ok);
        Assert.Equal(1, (await run.ViewOf(Ann)).TurnSeat);
        Assert.True((await ActAsync(run, Bob, "stand")).Ok);

        var done = await run.ViewOf(Ann);
        Assert.False(done.HandRunning);
        Assert.Equal((15, GamePlayerResult.Lost), (SeatOf(done, 0).Value, SeatOf(done, 0).Result));
        Assert.Equal((19, GamePlayerResult.Won), (SeatOf(done, 1).Value, SeatOf(done, 1).Result));
        Assert.Equal((Start - Bet, Start + Bet), (BalanceOf(Ann), BalanceOf(Bob)));
    }

    [Fact]
    public async Task The_dealer_hits_a_soft_seventeen()
    {
        var run = await AlonePlaysAsync(["Ts 9d"], "As 6c", "Kd");

        var result = await ActAsync(run, Ann, "stand");

        Assert.Equal([1, 6, 13], Hand(result.View!).Dealer.Select(c => c.Value));
        Assert.Equal(GamePlayerResult.Won, SeatOf(result.View!, 0).Result);
    }

    [Fact]
    public async Task A_timeout_stands_the_hand_which_settles_and_the_next_hand_is_dealt_five_seconds_later()
    {
        var run = await AlonePlaysAsync(["Ts 9d"], "Th 8c");
        Rig(["Ts 9d"], "Th 8c");

        await TickAfterAsync(run, TableRules.TurnTime);

        var view = await run.ViewOf(Ann);
        Assert.False(view.HandRunning);
        Assert.Equal(GamePlayerResult.Won, SeatOf(view, 0).Result);
        Assert.Equal(Start + Bet, BalanceOf(Ann));

        await TickAfterAsync(run, TableRules.BetweenHands - TimeSpan.FromSeconds(1));
        Assert.False((await run.ViewOf(Ann)).HandRunning);
        await TickAfterAsync(run, TimeSpan.FromSeconds(1));
        Assert.True((await run.ViewOf(Ann)).HandRunning);
        Assert.Equal([new Stake("bjtable:1:2", "1", Bet)], Bets());
    }

    [Fact]
    public async Task A_player_who_leaves_stands_even_out_of_turn_and_is_settled_with_the_hand()
    {
        var run = await TwoPlayAsync("Ts 6d", "Ts 9d", "Th 8c", "Kd");

        Assert.True((await run.Tables.LeaveAsync(Bob)).Ok);

        Assert.Null(await run.Tables.GetSeatedViewAsync(Bob));
        Assert.Equal(0, (await run.ViewOf(Ann)).TurnSeat);
        Assert.True((await ActAsync(run, Ann, "stand")).Ok);

        var done = await run.ViewOf(Ann);
        Assert.False(done.HandRunning);
        Assert.Equal(GamePlayerResult.Won, SeatOf(done, 1).Result);
        Assert.Equal((Start - Bet, Start + Bet), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Equal(2, _s.GameTransactions.Count);
        Assert.Empty(Bets());
    }

    [Fact]
    public async Task When_the_last_human_leaves_the_ai_seats_finish_the_hand_and_the_leaver_is_settled()
    {
        var run = await _s.StartAsync();
        Rig(["Ts 6d", "8s 7d"], "Th 9c", "5h Ks");
        await run.Tables.CreateAsync(Ann, "Ann", TableGameKind.Blackjack, Bet);
        await run.Tables.AddAiAsync(Ann);
        await run.Tables.TickAsync();

        Assert.True((await run.Tables.LeaveAsync(Ann)).Ok);

        Assert.Empty(run.Tables.List());
        Assert.Equal(Start - Bet, BalanceOf(Ann));
        Assert.Equal(-Bet, Assert.Single(_s.GameTransactions).Amount);
        Assert.Empty(Bets());
    }

    [Fact]
    public async Task An_ai_seat_hits_below_seventeen_and_stands_from_seventeen()
    {
        var run = await _s.StartAsync();
        Rig(["5s 6d", "Ts 5d"], "Th 8c", "Qs");
        await run.Tables.CreateAsync(Ann, "Ann", TableGameKind.Blackjack, Bet);
        await run.Tables.AddAiAsync(Ann);
        await run.Tables.TickAsync();
        Assert.True((await ActAsync(run, Ann, "stand")).Ok);

        await run.Tables.TickAsync();
        var aiHits = SeatOf(await run.ViewOf(Ann), 1);
        Assert.Equal([10, 5, 12], aiHits.Cards.Select(c => c.Value));
        Assert.True(aiHits.Busted);

        Assert.False((await run.ViewOf(Ann)).HandRunning);
    }

    [Fact]
    public async Task No_hand_is_dealt_while_no_human_is_back_or_can_cover_the_bet()
    {
        var run = await _s.StartAsync();
        Rig(["Ts 9d", "Ks Qd"], "Th 8c");
        await run.Tables.CreateAsync(Ann, "Ann", TableGameKind.Blackjack, Bet);
        await run.Tables.AddAiAsync(Ann);
        await ConnectAsync(run, Ann);
        await run.Tables.UserDisconnectedAsync(Ann);

        await run.Tables.TickAsync();

        Assert.False((await run.ViewOf(Ann)).HandRunning);
        Assert.Empty(Bets());

        await ConnectAsync(run, Ann);
        _s.Database.Repo.Users["1"].Tokens = Bet - 1;
        await run.Tables.TickAsync();

        Assert.False((await run.ViewOf(Ann)).HandRunning);
        Assert.Empty(Bets());

        _s.Database.Repo.Users["1"].Tokens = Bet;
        await run.Tables.TickAsync();

        Assert.True((await run.ViewOf(Ann)).HandRunning);
    }

    [Fact]
    public async Task A_player_who_cannot_cover_the_bet_sits_the_hand_out_while_the_others_play()
    {
        var run = await _s.StartAsync();
        await run.Tables.CreateAsync(Ann, "Ann", TableGameKind.Blackjack, Bet);
        await run.Tables.SitAsync(Bob, "Bob", 1, null);
        _s.Database.Repo.Users["2"].Tokens = 3;
        Rig(["Ts 9d"], "Th 8c");

        await run.Tables.TickAsync();

        var view = await run.ViewOf(Ann);
        Assert.Equal([0], Hand(view).Seats.Select(s => s.Seat));
        Assert.Equal(3, BalanceOf(Bob));
    }

    [Fact]
    public async Task An_action_for_another_games_table_is_refused()
    {
        var run = await AlonePlaysAsync(["Ts 9d"], "Th 8c");

        var poker = await run.Tables.ActAsync(Ann, "stand");

        Assert.Equal((TableStatus.Refused, TableRefusal.NotAllowed), (poker.Status, poker.Refusal));
        Assert.True((await run.ViewOf(Ann)).HandRunning);
    }

    #endregion

    #region Over a restart (AC13)

    [Fact]
    public async Task A_restart_mid_hand_brings_the_hand_back_and_it_plays_on_to_the_same_payout()
    {
        var run = await TwoPlayAsync("2s 3d", "4s 5d", "Th 7c", "Kd Qd");
        Assert.True((await ActAsync(run, Ann, "hit")).Ok);
        var (ann, bob) = (await run.ViewOf(Ann), await run.ViewOf(Bob));
        var balances = (BalanceOf(Ann), BalanceOf(Bob));
        var bets = Bets();
        var transactions = _s.Database.Repo.Transactions.Count;

        var again = await _s.StartAsync();

        var (annAfter, bobAfter) = (await again.ViewOf(Ann), await again.ViewOf(Bob));
        Assert.Equal(Show(ann), Show(annAfter));
        Assert.Equal(Show(bob), Show(bobAfter));
        Assert.Equal((ann.HandRunning, ann.TurnSeat, ann.MySeat), (annAfter.HandRunning, annAfter.TurnSeat, annAfter.MySeat));
        Assert.Equal(balances, (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Equal(bets, Bets());
        Assert.Equal(transactions, _s.Database.Repo.Transactions.Count);

        await ConnectAsync(again, Ann, Bob);
        Assert.True((await ActAsync(again, Bob, "hit")).Ok);
        Assert.True((await ActAsync(again, Ann, "stand")).Ok);
        Assert.True((await ActAsync(again, Bob, "stand")).Ok);
        Assert.False((await again.ViewOf(Ann)).HandRunning);
        Assert.Equal((Start - Bet, Start + Bet), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Equal(2, _s.GameTransactions.Count);
        Assert.Empty(Bets());
    }

    [Fact]
    public async Task A_restart_after_a_double_down_keeps_the_doubled_bet_and_pays_on_it()
    {
        var run = await TwoPlayAsync("5s 6d", "Ts 9d", "Th 7c", "Td");
        Assert.True((await ActAsync(run, Ann, "doubleDown")).Ok);
        Assert.Equal((Start - 2 * Bet, Start - Bet), (BalanceOf(Ann), BalanceOf(Bob)));

        var again = await _s.StartAsync();

        Assert.Equal(2 * Bet, SeatOf(await again.ViewOf(Ann), 0).Bet);
        Assert.Contains(Bets(), b => b is { Game: "bjtable:1:1", UserId: "1", Amount: 20 });
        await ConnectAsync(again, Ann, Bob);
        Assert.True((await ActAsync(again, Bob, "stand")).Ok);
        Assert.Equal((Start + 2 * Bet, Start + Bet), (BalanceOf(Ann), BalanceOf(Bob)));
    }

    [Fact]
    public async Task A_player_who_left_stays_in_the_hand_across_a_restart_and_is_settled_when_it_ends()
    {
        var run = await TwoPlayAsync("Ts 6d", "Ts 9d", "Th 8c", "Kd");
        Assert.True((await run.Tables.LeaveAsync(Bob)).Ok);

        var again = await _s.StartAsync();

        Assert.Null(await again.Tables.GetSeatedViewAsync(Bob));
        Assert.Equal(TableStatus.SeatTaken, (await again.Tables.SitAsync(Cid, "Cid", 1, 1)).Status);
        await ConnectAsync(again, Ann);
        Assert.True((await ActAsync(again, Ann, "stand")).Ok);
        Assert.False((await again.ViewOf(Ann)).HandRunning);
        Assert.Equal((Start - Bet, Start + Bet), (BalanceOf(Ann), BalanceOf(Bob)));
    }

    [Fact]
    public async Task A_hand_finished_at_the_deal_and_not_paid_is_paid_by_the_restore()
    {
        var run = await _s.StartAsync();
        Rig(["As Kd"], "Th 9c");
        await run.Tables.CreateAsync(Ann, "Ann", TableGameKind.Blackjack, Bet);
        _s.Store.FailSettleFor.Add("1");
        _s.Store.BeforeSettle = () => _s.Store.FailSaves = true;
        await run.Tables.TickAsync();
        _s.Store.FailSettleFor.Clear();
        _s.Store.BeforeSettle = null;
        _s.Store.FailSaves = false;
        Assert.Equal(Start - Bet, BalanceOf(Ann));

        var again = await _s.StartAsync();

        Assert.Equal(Start + Bet, BalanceOf(Ann));
        Assert.Empty(Bets());
        Assert.Equal(Bet, Assert.Single(_s.GameTransactions).Amount);
    }

    [Fact]
    public async Task A_bet_that_moved_on_without_the_game_cancels_the_restored_hand_and_gives_the_rest_back()
    {
        var run = await TwoPlayAsync("Ts 6d", "Ts 9d", "Th 8c", "Kd");
        Assert.Equal(10, await _s.Store.GiveBackAsync("1", "bjtable:1:1"));

        var again = await _s.StartAsync();

        Assert.False((await again.ViewOf(Ann)).HandRunning);
        Assert.Empty(Bets());
        Assert.Equal(Start, BalanceOf(Bob));
        Assert.Contains(_s.Logging.Lines, l => l.Message.Contains("cancelled at the restore"));
    }

    [Fact]
    public async Task A_saved_hand_that_cannot_be_replayed_is_dropped_and_its_bets_given_back()
    {
        var run = await TwoPlayAsync("Ts 6d", "Ts 9d", "Th 8c", "Kd");
        var saved = Saved(run);
        var broken = (BlackjackGameSnapshot)saved.Game;
        var record = broken.Hand! with { Moves = [new BlackjackMove(BlackjackMoveKind.Act, 1, BlackjackPlayerAction.Hit)] };
        await run.Saves.SaveAsync(Key, saved with { Game = new BlackjackGameSnapshot(record) }, _s.Clock.GetUtcNow());

        var again = await _s.StartAsync();

        Assert.Empty(again.Tables.List());
        Assert.Empty(Bets());
        Assert.Empty(_s.Store.Games);
        Assert.Equal((Start, Start), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Contains(_s.Logging.Lines, l => l.Message.Contains("dropped the saved game bjtable:1"));
    }

    [Fact]
    public async Task The_save_holds_the_deck_and_the_journal_and_the_table_comes_back_as_a_blackjack_table()
    {
        var run = await TwoPlayAsync("2s 3d", "4s 5d", "Th 7c", "Kd");
        Assert.True((await ActAsync(run, Ann, "hit")).Ok);

        var saved = Saved(run);

        Assert.Equal(TableGameKind.Blackjack, saved.Kind);
        var game = Assert.IsType<BlackjackGameSnapshot>(saved.Game);
        Assert.Equal([0, 1], game.Hand!.Seats);
        Assert.Equal(Bet, game.Hand.Bet);
        Assert.Equal([new BlackjackMove(BlackjackMoveKind.Act, 0, BlackjackPlayerAction.Hit)], game.Hand.Moves);
        Assert.Equal(7, game.Hand.Deck.Count);

        var again = await _s.StartAsync();
        var row = Assert.Single(again.Tables.List());
        Assert.Equal((TableGameKind.Blackjack, new TableStakes(0, Bet), 2), (row.Kind, row.Stakes, row.SeatsTaken));
    }

    #endregion

    private static string Show(TableView view) => System.Text.Json.JsonSerializer.Serialize(
        new { view.Id, view.Stakes, Seats = view.Seats.Select(x => (x.Seat, x.Name)), view.HandRunning, Hand = Hand(view), view.TurnSeat, view.MySeat },
        new System.Text.Json.JsonSerializerOptions { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } });
}
