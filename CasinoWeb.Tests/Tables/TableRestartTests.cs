using CasinoWeb.Data;
using CasinoWeb.Games.Poker;
using CasinoWeb.Tables;
using CasinoWeb.Tests.Poker;
using DiscordBot.Domain;
using DiscordBot.Services.Logging;
using Microsoft.AspNetCore.DataProtection;

namespace CasinoWeb.Tests.Tables;

/// <summary>
/// The poker tables over a restart: a new <see cref="Casino"/> over the same database, key ring and clock restores what the last
/// one saved (AC3 to AC5, AC7, AC11). Dropping a casino without stopping it is a crash. Same table as
/// <see cref="TableServiceTests"/>: Ann at seat 0 and Bob at seat 1 of a 5/10 table, Ann posts the small blind and acts first.
/// </summary>
public sealed class TableRestartTests
{
    private const ulong Ann = 1;
    private const ulong Bob = 2;
    private const ulong Cid = 3;
    private const ulong Dan = 4;
    private const long Start = SharedStorage.Start;
    private const string Key = "poker:1";

    private readonly SharedStorage _s = new();

    private long BalanceOf(ulong user) => _s.BalanceOf(user);

    private void Rig(int button = 0, int seats = 2) => _s.Decks.Enqueue(HoldemTestKit.Deck(button, seats, null, "2h 7s 9h Js 3d"));

    private List<Stake> Bets() => [.. _s.Store.Stakes.OrderBy(s => s.Game, StringComparer.Ordinal).ThenBy(s => s.UserId, StringComparer.Ordinal)];

    private TableSnapshot Saved(Casino run, string key = Key) => run.Saves.Read<TableSnapshot>(_s.Store.Games[key].State);

    private static HoldemStreet StreetOf(TableView view) => ((PokerHandView)view.Hand!).Street;

    /// <summary>Ann and Bob at table 1 with the first hand dealt: Ann has aces, Bob kings.</summary>
    private async Task<Casino> HeadsUpAsync()
    {
        var run = await _s.StartAsync();
        Rig();
        Assert.True((await run.Tables.CreateAsync(Ann, "Ann", TableGameKind.Poker, 10)).Ok);
        Assert.True((await run.Tables.SitAsync(Bob, "Bob", 1, null)).Ok);
        await run.Tables.TickAsync();
        Assert.True((await run.ViewOf(Ann)).HandRunning);
        return run;
    }

    private static async Task CheckOrCallAsync(Casino run)
    {
        var user = (await run.ViewOf(Bob)).TurnSeat == 0 ? Ann : Bob;
        var result = await run.Tables.ActAsync(user, "check");
        if (!result.Ok)
        {
            result = await run.Tables.ActAsync(user, "call");
        }

        Assert.True(result.Ok);
    }

    private static async Task PlayToAsync(Casino run, HoldemStreet street)
    {
        while (StreetOf(await run.ViewOf(Bob)) != street)
        {
            await CheckOrCallAsync(run);
        }
    }

    private static async Task CheckDownAsync(Casino run)
    {
        while ((await run.ViewOf(Bob)).HandRunning)
        {
            await CheckOrCallAsync(run);
        }
    }

    private static async Task ConnectAsync(Casino run, params ulong[] users)
    {
        foreach (var user in users)
        {
            await run.Tables.UserConnectedAsync(user);
        }
    }

    private async Task TickAfterAsync(Casino run, TimeSpan by)
    {
        _s.Clock.Advance(by);
        await run.Tables.TickAsync();
    }

    #region The hand comes back (AC3)

    [Theory]
    [InlineData(HoldemStreet.Preflop)]
    [InlineData(HoldemStreet.Flop)]
    [InlineData(HoldemStreet.Turn)]
    [InlineData(HoldemStreet.River)]
    [InlineData(HoldemStreet.Showdown)]
    public async Task A_restart_at_each_street_brings_the_hand_back_as_it_was(HoldemStreet street)
    {
        var run = await HeadsUpAsync();
        await PlayToAsync(run, street);
        var (ann, bob) = (await run.ViewOf(Ann), await run.ViewOf(Bob));
        var balances = (BalanceOf(Ann), BalanceOf(Bob));
        var bets = Bets();
        var transactions = _s.Database.Repo.Transactions.Count;

        var again = await _s.StartAsync();

        var (annAfter, bobAfter) = (await again.ViewOf(Ann), await again.ViewOf(Bob));
        Assert.Equal(Casino.ShowHand(ann), Casino.ShowHand(annAfter));
        Assert.Equal(Casino.ShowHand(bob), Casino.ShowHand(bobAfter));
        Assert.Equal((ann.HandRunning, ann.TurnSeat, ann.MySeat, ann.Stakes), (annAfter.HandRunning, annAfter.TurnSeat, annAfter.MySeat, annAfter.Stakes));
        Assert.Equal(balances, (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Equal(bets, Bets());
        Assert.Equal(transactions, _s.Database.Repo.Transactions.Count);
        var row = Assert.Single(again.Tables.List());
        Assert.Equal((1, 2, ann.HandRunning), (row.Id, row.SeatsTaken, row.HandRunning));
    }

    [Fact]
    public async Task A_save_written_before_tables_had_a_kind_restores_as_the_same_poker_table()
    {
        var run = await HeadsUpAsync();
        await PlayToAsync(run, HoldemStreet.Flop);
        var (ann, bob) = (await run.ViewOf(Ann), await run.ViewOf(Bob));
        var balances = (BalanceOf(Ann), BalanceOf(Bob));
        var bets = Bets();
        Assert.Equal(TableGameKind.Poker, Saved(run).Kind);
        RewriteWithoutKind(Key);

        var again = await _s.StartAsync();

        var (annAfter, bobAfter) = (await again.ViewOf(Ann), await again.ViewOf(Bob));
        Assert.Equal(Casino.ShowHand(ann), Casino.ShowHand(annAfter));
        Assert.Equal(Casino.ShowHand(bob), Casino.ShowHand(bobAfter));
        Assert.Equal((ann.Kind, ann.HandRunning, ann.TurnSeat, ann.Stakes), (annAfter.Kind, annAfter.HandRunning, annAfter.TurnSeat, annAfter.Stakes));
        Assert.Equal(balances, (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Equal(bets, Bets());
        Assert.Equal(TableGameKind.Poker, Assert.Single(again.Tables.List()).Kind);
        Assert.DoesNotContain(_s.Logging.Lines, l => l.Severity is ExtendedLogSeverity.Error or ExtendedLogSeverity.Warning);
        Assert.Equal(TableGameKind.Poker, Saved(again).Kind);
    }

    /// <summary>Turns a saved table into what an image that had only poker tables wrote: the same JSON without the game's kind.</summary>
    private void RewriteWithoutKind(string key)
    {
        var protector = _s.Keys.CreateProtector(GameSaves.Purpose);
        var envelope = System.Text.Json.Nodes.JsonNode.Parse(protector.Unprotect(_s.Store.Games[key].State))!.AsObject();
        Assert.True(envelope["State"]!.AsObject().Remove("Kind"));
        _s.Store.Games[key] = _s.Store.Games[key] with { State = protector.Protect(System.Text.Encoding.UTF8.GetBytes(envelope.ToJsonString())) };
    }

    [Fact]
    public async Task A_saved_table_under_another_games_key_is_dropped_with_its_bets_given_back_and_its_id_stays_reserved()
    {
        var run = await HeadsUpAsync();
        await PlayToAsync(run, HoldemStreet.Flop);
        var poker = _s.Store.Games[Key];
        // The key says Rock Paper Scissors, the table inside says poker (and that game has no table yet): the row cannot be restored.
        _s.Store.Games.Remove(Key);
        _s.Store.Games["rps:1"] = poker with { Game = "rps:1" };

        var again = await _s.StartAsync();

        Assert.Empty(again.Tables.List());
        Assert.Empty(_s.Store.Games);
        Assert.Empty(_s.Store.Stakes);
        Assert.Equal((Start, Start), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Contains(_s.Logging.Lines, l => l.Severity == ExtendedLogSeverity.Error && l.Message.Contains("dropped the saved game rps:1"));
        Assert.Equal(2, (await again.Tables.CreateAsync(Cid, "Cid", TableGameKind.Poker, 10)).View!.Id);
    }

    [Fact]
    public async Task The_restored_hand_plays_on_by_the_same_rules_and_pays_once()
    {
        var run = await HeadsUpAsync();
        await PlayToAsync(run, HoldemStreet.Turn);

        var again = await _s.StartAsync();
        await ConnectAsync(again, Ann, Bob);
        await CheckDownAsync(again);

        // Aces beat kings on the rigged board: Ann wins the 20 in the pot.
        Assert.Equal((Start + 10, Start - 10), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Empty(_s.Store.Stakes);
        Assert.Equal(2, _s.GameTransactions.Count);
        Assert.Equal(new SeatSnapshot(0, Ann, "Ann", 0, false), Saved(again).Seats[0]);
    }

    [Fact]
    public async Task Restarting_twice_in_a_row_gives_the_same_table_and_gives_back_nothing()
    {
        var run = await HeadsUpAsync();
        await PlayToAsync(run, HoldemStreet.Flop);
        var bets = Bets();

        var first = await _s.StartAsync();
        var second = await _s.StartAsync();

        Assert.Equal(Casino.ShowHand(await run.ViewOf(Ann)), Casino.ShowHand(await first.ViewOf(Ann)));
        Assert.Equal(Casino.ShowHand(await first.ViewOf(Ann)), Casino.ShowHand(await second.ViewOf(Ann)));
        Assert.Equal(bets, Bets());
        Assert.Equal((Start - 10, Start - 10), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.DoesNotContain(_s.Logging.Lines, l => l.Message.Contains("gave back"));
        await ConnectAsync(second, Ann, Bob);
        await CheckDownAsync(second);
        Assert.Equal((Start + 10, Start - 10), (BalanceOf(Ann), BalanceOf(Bob)));
    }

    [Fact]
    public async Task A_graceful_stop_then_a_start_brings_the_hand_back_the_same_way()
    {
        var run = await HeadsUpAsync();
        Assert.True((await run.Tables.ActAsync(Ann, "call")).Ok);
        var hand = Casino.ShowHand(await run.ViewOf(Ann));

        await run.Tables.StopAsync();
        var again = await _s.StartAsync();

        Assert.Equal(hand, Casino.ShowHand(await again.ViewOf(Ann)));
        Assert.Equal(2, Bets().Count);
        Assert.Equal((Start - 10, Start - 10), (BalanceOf(Ann), BalanceOf(Bob)));
    }

    [Fact]
    public async Task A_finished_hand_a_stop_could_not_pay_is_paid_at_the_next_start()
    {
        var run = await HeadsUpAsync();
        _s.Store.FailSaves = true;
        Assert.True((await run.Tables.ActAsync(Ann, "fold")).Ok);
        _s.Store.FailSaves = false;
        await run.Tables.StopAsync();
        Assert.Equal(2, Bets().Count);

        var again = await _s.StartAsync();

        Assert.Equal((Start - 5, Start + 5), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Empty(_s.Store.Stakes);
        Assert.Equal(2, _s.GameTransactions.Count);
        Assert.False((await again.ViewOf(Ann)).HandRunning);
    }

    [Fact]
    public async Task A_player_who_left_mid_hand_stays_in_the_pot_and_is_settled_when_the_restored_hand_ends()
    {
        var run = await _s.StartAsync();
        Rig(0, 3);
        await run.Tables.CreateAsync(Ann, "Ann", TableGameKind.Poker, 10);
        await run.Tables.SitAsync(Bob, "Bob", 1, null);
        await run.Tables.AddAiAsync(Ann);
        await run.Tables.TickAsync();
        Assert.True((await run.Tables.ActAsync(Ann, "call")).Ok);
        Assert.True((await run.Tables.LeaveAsync(Bob)).Ok);

        var again = await _s.StartAsync();

        Assert.Null(await again.Tables.GetSeatedViewAsync(Bob));
        Assert.Equal(new[] { 0, 2 }, (await again.ViewOf(Ann)).Seats.Select(s => s.Seat));
        Assert.Contains(Bets(), b => b is { Game: "poker:1:1", UserId: "2", Amount: 5 });
        // Bob's seat stays reserved to the hand, so a newcomer gets another one.
        Assert.Equal(TableStatus.SeatTaken, (await again.Tables.SitAsync(Cid, "Cid", 1, 1)).Status);
        Assert.Equal(3, (await again.Tables.SitAsync(Cid, "Cid", 1, null)).View!.MySeat);

        await ConnectAsync(again, Ann);
        for (var guard = 0; guard < 40 && (await again.ViewOf(Ann)).HandRunning; guard++)
        {
            var view = await again.ViewOf(Ann);
            if (view.TurnSeat == 0)
            {
                Assert.True((await again.Tables.ActAsync(Ann, "check")).Ok || (await again.Tables.ActAsync(Ann, "call")).Ok);
            }
            else
            {
                await TickAfterAsync(again, TimeSpan.FromSeconds(1));
            }
        }

        Assert.False((await again.ViewOf(Ann)).HandRunning);
        Assert.Equal(Start - 5, BalanceOf(Bob));
        Assert.Equal(-5, _s.GameTransactions.Single(t => t.UserID == "2").Amount);
        Assert.DoesNotContain(Bets(), b => b.UserId == "2");
    }

    [Fact]
    public async Task AI_seats_come_back_and_the_next_one_continues_the_numbering()
    {
        var run = await HeadsUpAsync();
        await run.Tables.AddAiAsync(Ann);

        var again = await _s.StartAsync();

        var view = await again.ViewOf(Ann);
        var ai = view.Seats.Single(s => s.IsAi);
        Assert.Equal(("AI 1", false), (ai.Name, ai.Away));
        var added = await again.Tables.AddAiAsync(Ann);
        Assert.Contains(added.View!.Seats, s => s.Name == "AI 2");
    }

    [Fact]
    public async Task Missed_turns_and_the_stand_up_flag_come_back_and_the_player_stands_up_after_the_hand()
    {
        var run = await HeadsUpAsync();
        _s.Decks.Enqueue(HoldemTestKit.Deck(1, 2, null, "2h 7s 9h Js 3d"));
        await TickAfterAsync(run, TableRules.TurnTime);
        await TickAfterAsync(run, TableRules.BetweenHands);
        Assert.True((await run.Tables.ActAsync(Bob, "call")).Ok);
        await TickAfterAsync(run, TableRules.TurnTime);
        Assert.Equal(new SeatSnapshot(0, Ann, "Ann", 2, true), Saved(run).Seats[0]);

        var again = await _s.StartAsync();

        Assert.Equal(new SeatSnapshot(0, Ann, "Ann", 2, true), Saved(again).Seats[0]);
        await ConnectAsync(again, Ann, Bob);
        await CheckDownAsync(again);
        Assert.Null(await again.Tables.GetSeatedViewAsync(Ann));
        Assert.NotNull(await again.Tables.GetSeatedViewAsync(Bob));
    }

    [Fact]
    public async Task A_deal_cancelled_before_the_stop_comes_back_as_a_table_without_a_hand()
    {
        var run = await HeadsUpAsync();
        Assert.True((await run.Tables.ActAsync(Ann, "fold")).Ok);
        _s.Store.FailDebits = true;
        await TickAfterAsync(run, TableRules.BetweenHands);
        _s.Store.FailDebits = false;
        await run.Tables.LeaveAsync(Bob); // the next save writes the table as the cancelled deal left it
        Assert.True(Saved(run).Hand is { Finished: true, Settled: true } && Saved(run).Game is PokerGameSnapshot { Hand: null });

        var again = await _s.StartAsync();

        Assert.False((await again.ViewOf(Ann)).HandRunning);
        Assert.True((await again.Tables.SitAsync(Cid, "Cid", 1, null)).Ok);
        await ConnectAsync(again, Ann, Cid);
        await TickAfterAsync(again, TableRules.BetweenHands);
        Assert.True((await again.ViewOf(Ann)).HandRunning);
        Assert.Contains(Bets(), b => b.Game == "poker:1:2");
    }

    #endregion

    #region Seats, ids and the table limit (AC3)

    [Fact]
    public async Task A_restored_member_cannot_sit_anywhere_else_or_open_a_second_table()
    {
        var run = await HeadsUpAsync();
        await run.Tables.CreateAsync(Cid, "Cid", TableGameKind.Poker, 10);

        var again = await _s.StartAsync();

        Assert.Equal(TableStatus.AlreadySeated, (await again.Tables.CreateAsync(Ann, "Ann", TableGameKind.Poker, 10)).Status);
        Assert.Equal(TableStatus.AlreadySeated, (await again.Tables.SitAsync(Ann, "Ann", 2, null)).Status);
        Assert.Equal(TableStatus.AlreadySeated, (await again.Tables.SitAsync(Cid, "Cid", 1, null)).Status);
        Assert.Equal(TableStatus.Ok, (await again.Tables.LeaveAsync(Ann)).Status);
        Assert.Equal(TableStatus.Ok, (await again.Tables.SitAsync(Ann, "Ann", 2, null)).Status);
    }

    [Fact]
    public async Task Restored_tables_count_towards_the_limit_and_a_new_table_never_takes_their_ids()
    {
        var run = await _s.StartAsync();
        for (ulong user = 101; user < 101 + TableRules.MaxTables; user++)
        {
            Assert.True((await run.Tables.CreateAsync(user, $"User {user}", TableGameKind.Poker, 10)).Ok);
        }

        var again = await _s.StartAsync();

        Assert.Equal(TableRules.MaxTables, again.Tables.List().Count);
        Assert.Equal(TableStatus.TooManyTables, (await again.Tables.CreateAsync(Ann, "Ann", TableGameKind.Poker, 10)).Status);
        Assert.Equal(TableStatus.Ok, (await again.Tables.LeaveAsync(105)).Status);
        var created = await again.Tables.CreateAsync(Ann, "Ann", TableGameKind.Poker, 10);
        Assert.Equal(TableStatus.Ok, created.Status);
        Assert.Equal(TableRules.MaxTables + 1, created.View!.Id);
    }

    [Fact]
    public async Task A_table_that_cannot_be_restored_still_keeps_its_id_from_the_new_tables()
    {
        var run = await HeadsUpAsync();
        await run.Tables.CreateAsync(Cid, "Cid", TableGameKind.Poker, 10);
        _s.Store.Games["poker:2"] = new SavedGame("poker:2", [1, 2, 3], DateTimeOffset.UtcNow);

        var again = await _s.StartAsync();

        Assert.Equal(1, Assert.Single(again.Tables.List()).Id);
        Assert.Equal(3, (await again.Tables.CreateAsync(Cid, "Cid", TableGameKind.Poker, 10)).View!.Id);
    }

    #endregion

    #region Waiting for the players (AC4)

    [Fact]
    public async Task Every_seated_human_starts_away_and_the_turn_has_no_clock()
    {
        var run = await HeadsUpAsync();

        var again = await _s.StartAsync();

        var view = await again.ViewOf(Ann);
        Assert.All(view.Seats, s => Assert.True(s.Away));
        Assert.Equal((0, null), (view.TurnSeat, view.TurnSecondsLeft));
        Assert.Null((await again.ViewOf(Bob)).TurnSecondsLeft);
    }

    [Fact]
    public async Task The_grace_counts_from_the_restore_not_from_the_save()
    {
        var run = await HeadsUpAsync();
        _s.Clock.Advance(TimeSpan.FromMinutes(9));
        var again = await _s.StartAsync();

        await TickAfterAsync(again, TableRules.Grace - TimeSpan.FromSeconds(1));
        Assert.NotNull(await again.Tables.GetSeatedViewAsync(Ann));
        Assert.True((await again.ViewOf(Ann)).HandRunning);

        await TickAfterAsync(again, TimeSpan.FromSeconds(1));
        // Both are gone: Ann folded for leaving and Bob won the pot, paid at once; the table closed.
        Assert.Empty(again.Tables.List());
        Assert.Equal((Start - 5, Start + 5), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Empty(_s.Store.Stakes);
        Assert.Empty(_s.Store.Games);
    }

    [Fact]
    public async Task The_turn_clock_starts_when_the_player_whose_turn_it_is_is_back()
    {
        var run = await HeadsUpAsync();
        var again = await _s.StartAsync();
        await ConnectAsync(again, Bob);

        // Ann's turn has no clock while she is away: nothing times out after the usual 30 s.
        await TickAfterAsync(again, TimeSpan.FromSeconds(50));
        var waiting = await again.ViewOf(Bob);
        Assert.True(waiting.HandRunning);
        Assert.Equal((0, null), (waiting.TurnSeat, waiting.TurnSecondsLeft));

        await ConnectAsync(again, Ann);
        Assert.Equal(30, (await again.ViewOf(Ann)).TurnSecondsLeft);
        Assert.Equal(30, again.Notifier.Updates.Last().Views[Ann]!.TurnSecondsLeft);

        await TickAfterAsync(again, TimeSpan.FromSeconds(29));
        Assert.True((await again.ViewOf(Ann)).HandRunning);
        await TickAfterAsync(again, TimeSpan.FromSeconds(1));
        // Ann cannot check, so her missed turn folds her.
        Assert.False((await again.ViewOf(Ann)).HandRunning);
        Assert.Equal((Start - 5, Start + 5), (BalanceOf(Ann), BalanceOf(Bob)));
    }

    [Fact]
    public async Task When_the_grace_of_the_player_to_act_ends_they_fold_and_leave()
    {
        var run = await HeadsUpAsync();
        var again = await _s.StartAsync();
        await ConnectAsync(again, Bob);

        await TickAfterAsync(again, TableRules.Grace);

        Assert.Null(await again.Tables.GetSeatedViewAsync(Ann));
        Assert.False((await again.ViewOf(Bob)).HandRunning);
        Assert.Equal((Start - 5, Start + 5), (BalanceOf(Ann), BalanceOf(Bob)));
    }

    [Fact]
    public async Task The_next_hand_is_dealt_five_seconds_after_the_restore_and_only_to_players_who_are_back()
    {
        var run = await HeadsUpAsync();
        await PlayToAsync(run, HoldemStreet.Showdown);
        var again = await _s.StartAsync();
        Assert.Equal(5, (await again.ViewOf(Ann)).NextHandSecondsLeft);

        await ConnectAsync(again, Ann);
        await TickAfterAsync(again, TimeSpan.FromSeconds(4));
        Assert.False((await again.ViewOf(Ann)).HandRunning);
        await TickAfterAsync(again, TimeSpan.FromSeconds(1));
        // Only Ann is back: one player is not a hand.
        Assert.False((await again.ViewOf(Ann)).HandRunning);

        await ConnectAsync(again, Bob);
        await again.Tables.TickAsync();
        Assert.True((await again.ViewOf(Ann)).HandRunning);
        Assert.Contains(Bets(), b => b.Game == "poker:1:2");
    }

    [Fact]
    public async Task A_table_waiting_between_hands_is_restored_however_long_ago_it_was_saved()
    {
        var run = await HeadsUpAsync();
        await PlayToAsync(run, HoldemStreet.Showdown);
        _s.Clock.Advance(TimeSpan.FromDays(3));

        var again = await _s.StartAsync();

        Assert.Equal(1, Assert.Single(again.Tables.List()).Id);
        Assert.NotNull(await again.Tables.GetSeatedViewAsync(Bob));
    }

    #endregion

    #region Reconciling with the bets in play (AC5, AC7)

    [Fact]
    public async Task Tokens_taken_for_an_action_the_save_never_recorded_are_given_back_and_the_player_acts_again()
    {
        var run = await HeadsUpAsync();
        _s.Store.FailSaves = true;
        Assert.True((await run.Tables.ActAsync(Ann, "call")).Ok); // the debit went through, the save did not
        _s.Store.FailSaves = false;
        Assert.Equal(Start - 10, BalanceOf(Ann));

        var again = await _s.StartAsync();

        Assert.Equal(Start - 5, BalanceOf(Ann));
        Assert.Contains(Bets(), b => b is { Game: "poker:1:1", UserId: "1", Amount: 5 });
        Assert.Contains(_s.Logging.Lines, l => l.Message.Contains("gave back 5 tokens to user 1, table 1, hand 1"));
        var view = await again.ViewOf(Ann);
        Assert.True(view.HandRunning);
        Assert.Equal(0, view.TurnSeat);
        Assert.Equal(5, ((PokerHandView)view.Hand!).Options!.CallAmount);
        await ConnectAsync(again, Ann, Bob);
        await CheckDownAsync(again);
        Assert.Equal((Start + 10, Start - 10), (BalanceOf(Ann), BalanceOf(Bob)));
    }

    [Fact]
    public async Task A_bet_that_is_gone_means_the_money_moved_on_and_the_hand_is_cancelled_with_its_remaining_bets_given_back()
    {
        var run = await HeadsUpAsync();
        // What an older image's start does with Bob's bet while the game stays saved.
        Assert.Equal(10, await _s.Store.GiveBackAsync("2", "poker:1:1"));

        var again = await _s.StartAsync();

        Assert.Equal((Start, Start), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Empty(_s.Store.Stakes);
        Assert.Contains(_s.Logging.Lines, l => l.Severity == ExtendedLogSeverity.Warning && l.Message.Contains("table 1, hand 1 cancelled at the restore") && l.Message.Contains("user 2 has 0"));
        var view = await again.ViewOf(Ann);
        Assert.False(view.HandRunning);
        Assert.Equal(2, view.Seats.Count);
        Assert.Null(Saved(again).Hand);
        Assert.Empty(_s.GameTransactions);

        // The table carries on: the next hand is number 2, so no bet is keyed like the cancelled one.
        await ConnectAsync(again, Ann, Bob);
        await TickAfterAsync(again, TableRules.BetweenHands);
        Assert.True((await again.ViewOf(Ann)).HandRunning);
        Assert.Contains(Bets(), b => b.Game == "poker:1:2");
    }

    [Fact]
    public async Task A_bet_below_what_the_saved_hand_holds_cancels_the_hand_too()
    {
        var run = await HeadsUpAsync();
        Assert.Equal(2, await _s.Store.GiveBackAsync("1", "poker:1:1", 2));

        var again = await _s.StartAsync();

        Assert.False((await again.ViewOf(Ann)).HandRunning);
        Assert.Equal((Start, Start), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Empty(_s.Store.Stakes);
    }

    [Fact]
    public async Task A_running_hand_saved_more_than_ten_minutes_ago_is_cancelled_and_the_table_kept()
    {
        var run = await HeadsUpAsync();
        _s.Clock.Advance(TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(1));

        var again = await _s.StartAsync();

        Assert.Equal((Start, Start), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Empty(_s.Store.Stakes);
        Assert.Contains(_s.Logging.Lines, l => l.Message.Contains("hand 1 cancelled at the restore") && l.Message.Contains("more than 10"));
        var view = await again.ViewOf(Ann);
        Assert.False(view.HandRunning);
        Assert.Equal(2, view.Seats.Count);
    }

    [Fact]
    public async Task A_running_hand_saved_exactly_ten_minutes_ago_is_still_restored()
    {
        var run = await HeadsUpAsync();
        _s.Clock.Advance(TimeSpan.FromMinutes(10));

        var again = await _s.StartAsync();

        Assert.True((await again.ViewOf(Ann)).HandRunning);
        Assert.Equal(2, Bets().Count);
    }

    [Fact]
    public async Task A_finished_hand_nobody_was_paid_for_is_paid_at_the_restore()
    {
        var run = await HeadsUpAsync();
        _s.Store.FailSettleFor.UnionWith(["1", "2"]);
        _s.Store.BeforeSettle = () => _s.Store.FailSaves = true; // the finished hand is saved, then the process dies
        Assert.True((await run.Tables.ActAsync(Ann, "fold")).Ok);
        Assert.True(Saved(run).Hand is { Finished: true, Settled: false });
        _s.Store.FailSettleFor.Clear();
        _s.Store.BeforeSettle = null;
        _s.Store.FailSaves = false;
        _s.Clock.Advance(TimeSpan.FromMinutes(30)); // old, but a finished hand is paid whatever its age

        var again = await _s.StartAsync();

        Assert.Equal((Start - 5, Start + 5), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Empty(_s.Store.Stakes);
        Assert.Equal(2, _s.GameTransactions.Count);
        Assert.True(Saved(again).Hand is { Finished: true, Settled: true });
        Assert.False((await again.ViewOf(Ann)).HandRunning);
    }

    [Fact]
    public async Task A_settlement_that_fails_at_the_restore_gives_the_bet_back_at_that_start_and_logs_what_is_owed()
    {
        var run = await HeadsUpAsync();
        _s.Store.BeforeSettle = () => _s.Store.FailSaves = true;
        _s.Store.FailSettleFor.UnionWith(["1", "2"]);
        Assert.True((await run.Tables.ActAsync(Ann, "fold")).Ok);
        _s.Store.BeforeSettle = null;
        _s.Store.FailSaves = false;

        await _s.StartAsync(); // the payments still fail

        Assert.Equal((Start, Start), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Empty(_s.Store.Stakes);
        Assert.Contains(_s.Logging.Lines, l => l.Severity == ExtendedLogSeverity.Error && l.Message.Contains("could not settle") && l.Message.Contains("user 2: owed 15 tokens"));
        Assert.Contains(_s.Logging.Lines, l => l.Message.Contains("gave back 10 tokens to user 2, game poker:1:1"));
    }

    [Fact]
    public async Task A_finished_hand_whose_players_were_all_paid_before_the_crash_pays_nobody_again()
    {
        var run = await HeadsUpAsync();
        _s.Store.BeforeSettle = () => _s.Store.FailSaves = true;
        Assert.True((await run.Tables.ActAsync(Ann, "fold")).Ok);
        Assert.Equal((Start - 5, Start + 5), (BalanceOf(Ann), BalanceOf(Bob)));
        _s.Store.BeforeSettle = null;
        _s.Store.FailSaves = false;

        var again = await _s.StartAsync();

        Assert.Equal((Start - 5, Start + 5), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Equal(2, _s.GameTransactions.Count);
        Assert.Contains(_s.Logging.Lines, l => l.Severity == ExtendedLogSeverity.Warning && l.Message.Contains("no bet in play to settle table 1, hand 1 of user 1"));
        Assert.True(Saved(again).Hand is { Finished: true, Settled: true });
    }

    [Fact]
    public async Task A_finished_hand_paid_to_one_player_before_the_crash_settles_only_the_other()
    {
        var run = await HeadsUpAsync();
        _s.Store.FailSettleFor.Add("1"); // Ann's payment fails, Bob's goes through
        _s.Store.BeforeSettle = () => _s.Store.FailSaves = true;
        Assert.True((await run.Tables.ActAsync(Ann, "fold")).Ok);
        _s.Store.FailSettleFor.Clear();
        _s.Store.BeforeSettle = null;
        _s.Store.FailSaves = false;
        Assert.Equal((Start - 5, Start + 5), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Single(_s.GameTransactions);

        await _s.StartAsync();

        Assert.Equal((Start - 5, Start + 5), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Equal(2, _s.GameTransactions.Count);
        Assert.Empty(_s.Store.Stakes);
    }

    [Fact]
    public async Task A_stand_up_flag_on_an_unpaid_finished_hand_is_applied_when_it_is_paid()
    {
        var run = await HeadsUpAsync();
        _s.Decks.Enqueue(HoldemTestKit.Deck(1, 2, null, "2h 7s 9h Js 3d"));
        await TickAfterAsync(run, TableRules.TurnTime);
        await TickAfterAsync(run, TableRules.BetweenHands);
        Assert.True((await run.Tables.ActAsync(Bob, "call")).Ok);
        await TickAfterAsync(run, TableRules.TurnTime); // Ann's second missed turn flags her to stand up after the hand
        _s.Store.FailSettleFor.UnionWith(["1", "2"]);
        _s.Store.BeforeSettle = () => _s.Store.FailSaves = true;
        await CheckDownAsync(run);
        _s.Store.FailSettleFor.Clear();
        _s.Store.BeforeSettle = null;
        _s.Store.FailSaves = false;
        Assert.True(Saved(run).Hand is { Finished: true, Settled: false });
        Assert.True(Saved(run).Seats[0].StandUpAfterHand);

        var again = await _s.StartAsync();

        Assert.Null(await again.Tables.GetSeatedViewAsync(Ann));
        Assert.NotNull(await again.Tables.GetSeatedViewAsync(Bob));
        Assert.Empty(_s.Store.Stakes);
    }

    #endregion

    #region Games that cannot be restored (AC11, AC12)

    [Fact]
    public async Task A_corrupt_save_is_dropped_its_bets_are_given_back_and_the_start_goes_on()
    {
        var run = await HeadsUpAsync();
        _s.Store.Games[Key] = new SavedGame(Key, [1, 2, 3], DateTimeOffset.UtcNow);

        var again = await _s.StartAsync();

        Assert.Empty(again.Tables.List());
        Assert.Empty(_s.Store.Games);
        Assert.Empty(_s.Store.Stakes);
        Assert.Equal((Start, Start), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Contains(_s.Logging.Lines, l => l.Severity == ExtendedLogSeverity.Error && l.Message.Contains("dropped the saved game poker:1"));
        Assert.Null(await again.Tables.GetSeatedViewAsync(Ann));
    }

    [Fact]
    public async Task A_save_made_under_other_keys_is_dropped_the_same_way()
    {
        await HeadsUpAsync();
        _s.Keys = new EphemeralDataProtectionProvider();

        var again = await _s.StartAsync();

        Assert.Empty(again.Tables.List());
        Assert.Empty(_s.Store.Games);
        Assert.Empty(_s.Store.Stakes);
        Assert.Equal((Start, Start), (BalanceOf(Ann), BalanceOf(Bob)));
    }

    [Fact]
    public async Task A_hand_the_rules_no_longer_replay_drops_the_game_and_gives_its_bets_back()
    {
        var run = await HeadsUpAsync();
        var snapshot = Saved(run);
        var poker = (PokerGameSnapshot)snapshot.Game;
        // Bob checks out of turn: no rules accepted that.
        var broken = snapshot with { Game = poker with { Hand = poker.Hand! with { Moves = [new PokerMove(PokerMoveKind.Act, 1, HoldemActionKind.Check)] } } };
        await run.Saves.SaveAsync(Key, broken, _s.Clock.GetUtcNow());

        var again = await _s.StartAsync();

        Assert.Empty(again.Tables.List());
        Assert.Empty(_s.Store.Stakes);
        Assert.Equal((Start, Start), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Contains(_s.Logging.Lines, l => l.Severity == ExtendedLogSeverity.Error && l.Message.Contains("cannot be replayed"));
    }

    [Fact]
    public async Task A_saved_hand_that_contradicts_its_replay_drops_the_game()
    {
        var run = await HeadsUpAsync();
        var snapshot = Saved(run);
        await run.Saves.SaveAsync(Key, snapshot with { Hand = snapshot.Hand! with { Finished = true } }, _s.Clock.GetUtcNow());

        var again = await _s.StartAsync();

        Assert.Empty(again.Tables.List());
        Assert.Empty(_s.Store.Stakes);
    }

    [Fact]
    public async Task A_row_holding_another_table_is_dropped()
    {
        var run = await HeadsUpAsync();
        _s.Store.Games["poker:7"] = _s.Store.Games[Key] with { Game = "poker:7" };

        var again = await _s.StartAsync();

        Assert.Equal(1, Assert.Single(again.Tables.List()).Id);
        Assert.DoesNotContain("poker:7", _s.Store.Games.Keys);
        Assert.Contains(_s.Logging.Lines, l => l.Message.Contains("dropped the saved game poker:7"));
    }

    [Fact]
    public async Task One_bad_save_does_not_stop_the_other_tables_from_coming_back()
    {
        var run = await _s.StartAsync();
        Rig();
        Rig();
        await run.Tables.CreateAsync(Ann, "Ann", TableGameKind.Poker, 10);
        await run.Tables.SitAsync(Bob, "Bob", 1, null);
        await run.Tables.CreateAsync(Cid, "Cid", TableGameKind.Poker, 10);
        await run.Tables.SitAsync(Dan, "Dan", 2, null);
        await run.Tables.TickAsync();
        _s.Store.Games[Key] = new SavedGame(Key, [9], DateTimeOffset.UtcNow);

        var again = await _s.StartAsync();

        Assert.Equal(2, Assert.Single(again.Tables.List()).Id);
        Assert.True((await again.ViewOf(Cid)).HandRunning);
        Assert.Equal((Start, Start), (BalanceOf(Ann), BalanceOf(Bob)));
        Assert.Equal((Start - 5, Start - 10), (BalanceOf(Cid), BalanceOf(Dan)));
        Assert.Equal(2, Bets().Count);
        Assert.Equal("poker:2", Assert.Single(_s.Store.Games.Keys));
    }

    [Fact]
    public async Task Bets_in_play_that_no_restored_game_holds_are_given_back_after_the_restore()
    {
        var run = await HeadsUpAsync();
        _s.Database.Repo.Users["9"] = new CasinoUser { UserID = "9", Tokens = 900 };
        _s.Store.Hold("9", "blackjack:abc", 100);
        _s.Store.Hold("9", "poker:5:3", 20);

        await _s.StartAsync();

        Assert.Equal(1020, BalanceOf(9UL));
        Assert.Equal(2, Bets().Count);
        Assert.All(Bets(), b => Assert.Equal("poker:1:1", b.Game));
    }

    #endregion

}
