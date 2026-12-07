using CasinoWeb.Data;
using CasinoWeb.Games;
using CasinoWeb.Tests.Tables;
using DiscordBot.Domain;
using DiscordBot.Services.Fun.Casino;
using DiscordBot.Services.Logging;
using Microsoft.AspNetCore.DataProtection;
using static CasinoWeb.Tests.RiggedBlackjack;

namespace CasinoWeb.Tests.Data;

/// <summary>
/// Blackjack hands and slots hold offers over a restart (AC8 to AC11): a new <see cref="Casino"/> over the same database, key
/// ring and clock restores what the last one saved. A graceful stop is <see cref="RestartAsync"/> with <c>true</c>; dropping the
/// casino without stopping it is a crash.
/// </summary>
public sealed class GameRestartTests
{
    private const ulong Ann = 1;
    private const ulong Bob = 2;
    private const long Start = SharedStorage.Start;

    private readonly SharedStorage _s = new();

    private long Balance(ulong user) => _s.BalanceOf(user);

    private static string HandKey(BlackjackPlay play) => $"blackjack:{play.Hand!.HandId}";

    private async Task<Casino> RestartAsync(Casino run, bool gracefully)
    {
        if (gracefully)
        {
            await run.Blackjack.StopAsync();
            await run.Slots.StopAsync();
        }

        return await _s.StartAsync();
    }

    private Task<BlackjackPlay> DealAsync(Casino run, ulong user, long bet, params int[] cards)
    {
        _s.BlackjackDecks.Enqueue(Cards(cards));
        return run.Blackjack.DealAsync(user, bet);
    }

    private async Task<BlackjackHandView> OpenHandAsync(Casino run, ulong user) =>
        (await run.Blackjack.GetOpenHandAsync(user, Balance(user)))!;

    private static int[] Values(IEnumerable<Card> cards) => [.. cards.Select(c => c.Value)];

    private bool Logged(string text) => _s.Logging.Lines.Any(l => l.Message.Contains(text));

    #region Blackjack (AC9)

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_hand_dealt_before_the_restart_plays_on_with_the_same_cards_and_bet_and_is_paid_once(bool gracefully)
    {
        var run = await _s.StartAsync();
        var deal = await DealAsync(run, Ann, 100, 10, 10, 9, 7);

        run = await RestartAsync(run, gracefully);

        var hand = await OpenHandAsync(run, Ann);
        Assert.Equal(deal.Hand!.HandId, hand.HandId);
        Assert.Equal(100, hand.Bet);
        Assert.Equal([10, 9], Values(hand.PlayerCards));
        Assert.Equal([10], Values(hand.DealerCards));
        Assert.Equal([BlackjackPlayerAction.Hit, BlackjackPlayerAction.Stand, BlackjackPlayerAction.DoubleDown], hand.Allowed);
        Assert.Equal(Start - 100, Balance(Ann));
        Assert.Equal([new Stake(HandKey(deal), "1", 100)], _s.Store.Stakes);
        Assert.DoesNotContain(_s.Logging.Lines, l => l.Message.Contains("gave back"));

        var stand = await run.Blackjack.ActAsync(Ann, BlackjackPlayerAction.Stand);

        Assert.Equal(GamePlayerResult.Won, stand.Hand!.Result);
        Assert.Equal(Start + 100, Balance(Ann));
        Assert.Empty(_s.Store.Stakes);
        Assert.Empty(_s.Store.Games);
        Assert.Single(_s.GameTransactions);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_hand_after_a_hit_draws_the_next_card_of_the_same_deck(bool gracefully)
    {
        var run = await _s.StartAsync();
        await DealAsync(run, Ann, 100, 2, 10, 3, 7, 4, 6);
        await run.Blackjack.ActAsync(Ann, BlackjackPlayerAction.Hit);

        run = await RestartAsync(run, gracefully);

        Assert.Equal(new[] { 2, 3, 4 }, Values((await OpenHandAsync(run, Ann)).PlayerCards));
        var hit = await run.Blackjack.ActAsync(Ann, BlackjackPlayerAction.Hit);
        Assert.Equal([2, 3, 4, 6], Values(hit.Hand!.PlayerCards));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_double_down_whose_payment_did_not_go_through_is_paid_by_the_restart_from_the_saved_hand(bool gracefully)
    {
        // 5 + 6 doubled on a 10 is 21 against 17: a win of 200 on a bet of 200.
        var run = await _s.StartAsync();
        var deal = await DealAsync(run, Ann, 100, 5, 10, 6, 7, 10);
        _s.Database.Repo.FailAdjust = true;
        var play = await run.Blackjack.ActAsync(Ann, BlackjackPlayerAction.DoubleDown);
        Assert.Equal(BlackjackStatus.Failed, play.Status);
        _s.Database.Repo.FailAdjust = false;
        Assert.Equal(Start - 200, Balance(Ann));
        Assert.Equal([new Stake(HandKey(deal), "1", 200)], _s.Store.Stakes);

        run = await RestartAsync(run, gracefully);

        Assert.Equal(Start + 200, Balance(Ann));
        Assert.Empty(_s.Store.Stakes);
        Assert.Empty(_s.Store.Games);
        Assert.Equal(200, Assert.Single(_s.GameTransactions).Amount);
        Assert.Null(await run.Blackjack.GetOpenHandAsync(Ann, Balance(Ann)));
    }

    [Fact]
    public async Task A_double_down_taken_but_not_saved_gives_the_surplus_back_and_the_hand_plays_on_with_the_first_bet()
    {
        var run = await _s.StartAsync();
        var deal = await DealAsync(run, Ann, 100, 5, 10, 6, 7, 10);
        // The crash fell between the second bet and the save of the hand.
        Assert.True(await _s.Store.TryDebitAsync("1", HandKey(deal), 100));
        Assert.Equal(Start - 200, Balance(Ann));

        run = await RestartAsync(run, gracefully: false);

        Assert.Equal(Start - 100, Balance(Ann));
        Assert.Equal([new Stake(HandKey(deal), "1", 100)], _s.Store.Stakes);
        Assert.Equal(100, (await OpenHandAsync(run, Ann)).Bet);
        Assert.True(Logged("gave back 100 tokens to user 1"));
        var play = await run.Blackjack.ActAsync(Ann, BlackjackPlayerAction.DoubleDown);
        Assert.Equal(Start + 200, Balance(Ann));
        Assert.Equal(400, play.Hand!.Credited);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_natural_blackjack_saved_but_not_paid_is_paid_by_the_restart_once(bool gracefully)
    {
        var run = await _s.StartAsync();
        var savedBeforePaying = false;
        _s.Store.BeforeSettle = () =>
        {
            savedBeforePaying = _s.Store.Games.Count == 1;
            throw new InvalidOperationException("The casino stopped before paying.");
        };
        var deal = await DealAsync(run, Ann, 100, 1, 10, 13, 7);
        Assert.Equal(BlackjackStatus.Failed, deal.Status);
        Assert.True(savedBeforePaying);
        _s.Store.BeforeSettle = null;
        Assert.Equal(Start - 100, Balance(Ann));

        run = await RestartAsync(run, gracefully);

        Assert.Equal(Start + 100, Balance(Ann));
        Assert.Empty(_s.Store.Stakes);
        Assert.Empty(_s.Store.Games);
        Assert.Equal(100, Assert.Single(_s.GameTransactions).Amount);

        await RestartAsync(run, gracefully: false);

        Assert.Equal(Start + 100, Balance(Ann));
        Assert.Single(_s.GameTransactions);
    }

    [Fact]
    public async Task A_settlement_that_fails_at_the_restore_logs_what_is_owed_and_the_bet_stays_in_play_for_the_next_start()
    {
        var run = await _s.StartAsync();
        var deal = await DealAsync(run, Ann, 100, 5, 10, 6, 7, 10);
        _s.Database.Repo.FailAdjust = true;
        await run.Blackjack.ActAsync(Ann, BlackjackPlayerAction.DoubleDown);

        await _s.StartAsync();

        Assert.True(Logged("is given back right after this restore, so credit the 200 tokens of winnings above it"));
        Assert.Equal([new Stake(HandKey(deal), "1", 200)], _s.Store.Stakes);
        _s.Database.Repo.FailAdjust = false;
        await _s.StartAsync();
        Assert.Empty(_s.Store.Stakes);
        Assert.Equal(Start, Balance(Ann));
    }

    [Fact]
    public async Task A_hand_paid_just_before_a_crash_is_not_paid_again()
    {
        var run = await _s.StartAsync();
        _s.Store.FailDeletes = true;
        await DealAsync(run, Ann, 100, 1, 10, 13, 7);
        _s.Store.FailDeletes = false;
        Assert.Equal(Start + 100, Balance(Ann));
        Assert.Single(_s.Store.Games);

        run = await RestartAsync(run, gracefully: false);

        Assert.Equal(Start + 100, Balance(Ann));
        Assert.Single(_s.GameTransactions);
        Assert.Empty(_s.Store.Games);
        Assert.Null(await run.Blackjack.GetOpenHandAsync(Ann, Balance(Ann)));
        Assert.True(Logged("its bet is no longer in play"));
    }

    [Fact]
    public async Task A_hand_whose_bet_is_gone_is_dropped_and_nothing_is_paid()
    {
        var run = await _s.StartAsync();
        var deal = await DealAsync(run, Ann, 100, 10, 10, 9, 7);
        await _s.Store.GiveBackAsync("1", HandKey(deal));

        run = await RestartAsync(run, gracefully: false);

        Assert.Null(await run.Blackjack.GetOpenHandAsync(Ann, Balance(Ann)));
        Assert.Empty(_s.Store.Games);
        Assert.Equal(Start, Balance(Ann));
        Assert.Empty(_s.GameTransactions);
    }

    [Fact]
    public async Task A_bet_below_what_the_saved_hand_reserved_drops_the_hand_and_gives_back_what_is_left()
    {
        var run = await _s.StartAsync();
        var deal = await DealAsync(run, Ann, 100, 10, 10, 9, 7);
        await _s.Store.GiveBackAsync("1", HandKey(deal), 40);

        run = await RestartAsync(run, gracefully: false);

        Assert.Null(await run.Blackjack.GetOpenHandAsync(Ann, Balance(Ann)));
        Assert.Equal(Start, Balance(Ann));
        Assert.Empty(_s.Store.Stakes);
        Assert.Empty(_s.Store.Games);
        Assert.Empty(_s.GameTransactions);
        Assert.True(Logged("below the 100 the saved hand reserved"));
    }

    [Fact]
    public async Task A_corrupt_save_drops_that_hand_gives_its_bet_back_and_the_others_are_restored()
    {
        var run = await _s.StartAsync();
        var ann = await DealAsync(run, Ann, 100, 10, 10, 9, 7);
        var bob = await DealAsync(run, Bob, 50, 10, 10, 8, 7);
        _s.Store.Games[HandKey(ann)] = _s.Store.Games[HandKey(ann)] with { State = [1, 2, 3, 4] };

        run = await RestartAsync(run, gracefully: false);

        Assert.Null(await run.Blackjack.GetOpenHandAsync(Ann, Balance(Ann)));
        Assert.Equal(Start, Balance(Ann));
        Assert.Equal(bob.Hand!.HandId, (await OpenHandAsync(run, Bob)).HandId);
        Assert.Equal(Start - 50, Balance(Bob));
        Assert.Equal([new Stake(HandKey(bob), "2", 50)], _s.Store.Stakes);
        Assert.Equal([HandKey(bob)], [.. _s.Store.Games.Keys]);
        Assert.True(Logged($"dropped the saved game {HandKey(ann)}"));
    }

    [Fact]
    public async Task A_save_under_other_keys_is_dropped_and_its_bet_given_back()
    {
        var run = await _s.StartAsync();
        await DealAsync(run, Ann, 100, 10, 10, 9, 7);
        _s.Keys = new EphemeralDataProtectionProvider();

        run = await RestartAsync(run, gracefully: false);

        Assert.Null(await run.Blackjack.GetOpenHandAsync(Ann, Balance(Ann)));
        Assert.Equal(Start, Balance(Ann));
        Assert.Empty(_s.Store.Stakes);
        Assert.Empty(_s.Store.Games);
    }

    [Fact]
    public async Task The_idle_timeout_counts_from_the_restore()
    {
        var run = await _s.StartAsync();
        await DealAsync(run, Ann, 100, 10, 10, 9, 7);
        var timeout = TimeSpan.FromMinutes(_s.Settings.Casino.GameTimeoutMinutes);
        _s.Clock.Advance(timeout - TimeSpan.FromSeconds(1));

        run = await RestartAsync(run, gracefully: true);
        _s.Clock.Advance(timeout - TimeSpan.FromSeconds(1));
        await run.Blackjack.SweepIdleHandsAsync();

        Assert.NotNull(await run.Blackjack.GetOpenHandAsync(Ann, Balance(Ann)));
        _s.Clock.Advance(TimeSpan.FromSeconds(1));
        await run.Blackjack.SweepIdleHandsAsync();
        Assert.Null(await run.Blackjack.GetOpenHandAsync(Ann, Balance(Ann)));
        Assert.Equal(Start + 100, Balance(Ann));
    }

    [Fact]
    public async Task Restarting_twice_in_a_row_gives_the_same_hand()
    {
        var run = await _s.StartAsync();
        var deal = await DealAsync(run, Ann, 100, 2, 10, 3, 7, 4, 6);
        await run.Blackjack.ActAsync(Ann, BlackjackPlayerAction.Hit);

        run = await RestartAsync(run, gracefully: true);
        run = await RestartAsync(run, gracefully: false);

        var hand = await OpenHandAsync(run, Ann);
        Assert.Equal(deal.Hand!.HandId, hand.HandId);
        Assert.Equal([2, 3, 4], Values(hand.PlayerCards));
        Assert.Equal([new Stake(HandKey(deal), "1", 100)], _s.Store.Stakes);
        Assert.Equal(Start - 100, Balance(Ann));
    }

    [Fact]
    public async Task A_hand_the_save_of_the_next_action_did_not_reach_plays_on_from_the_last_save()
    {
        var run = await _s.StartAsync();
        await DealAsync(run, Ann, 100, 2, 10, 3, 7, 4, 6);
        _s.Store.FailSaves = true;
        await run.Blackjack.ActAsync(Ann, BlackjackPlayerAction.Hit);
        _s.Store.FailSaves = false;

        run = await RestartAsync(run, gracefully: false);

        // The saved hand is the one after the deal: the hit is played again, from the same deck.
        var hand = await OpenHandAsync(run, Ann);
        Assert.Equal([2, 3], Values(hand.PlayerCards));
        Assert.Equal(new[] { 2, 3, 4 }, Values((await run.Blackjack.ActAsync(Ann, BlackjackPlayerAction.Hit)).Hand!.PlayerCards));
    }

    [Fact]
    public async Task A_stopped_casino_refuses_changes_to_a_hand_and_the_next_start_still_restores_it()
    {
        var run = await _s.StartAsync();
        await DealAsync(run, Ann, 100, 10, 10, 9, 7);

        await run.Blackjack.StopAsync();
        var refused = await run.Blackjack.ActAsync(Ann, BlackjackPlayerAction.Stand);

        Assert.Equal(BlackjackStatus.Failed, refused.Status);
        run = await _s.StartAsync();
        Assert.Equal(GamePlayerResult.Won, (await run.Blackjack.ActAsync(Ann, BlackjackPlayerAction.Stand)).Hand!.Result);
    }

    #endregion

    #region Slots hold offers (AC10)

    private static int StopOf(int reel, SlotSymbol symbol) => SlotMachine.Reels[reel].ToList().IndexOf(symbol);

    /// <summary>A losing spin that offers a hold: a cherry, a lemon and a grape.</summary>
    private static async Task<SlotsHold> SpinForOfferAsync(Casino run, ulong user)
    {
        run.SlotRandom.Enqueue(StopOf(0, SlotSymbol.Cherry), StopOf(1, SlotSymbol.Lemon), StopOf(2, SlotSymbol.Grape), 0);
        var spin = await run.Slots.SpinAsync(user, 10);
        Assert.Equal(SlotsStatus.Ok, spin.Status);
        return spin.Hold!;
    }

    /// <summary>The held cherry stays and the other two reels roll to a second cherry and a lemon: a pair pays 2x.</summary>
    private static void RigPairOfCherries(Casino run) => run.SlotRandom.Enqueue(StopOf(1, SlotSymbol.Cherry), StopOf(2, SlotSymbol.Lemon));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_offer_comes_back_with_its_held_reels_and_can_be_spent_once(bool gracefully)
    {
        var run = await _s.StartAsync();
        var offer = await SpinForOfferAsync(run, Ann);
        await run.Slots.ToggleHoldAsync(Ann, offer.OfferId, 0);
        Assert.Equal(Start - 10, Balance(Ann));

        run = await RestartAsync(run, gracefully);

        // The reel held before the restart is still held: flipping a second one shows both.
        var toggled = await run.Slots.ToggleHoldAsync(Ann, offer.OfferId, 1);
        Assert.Equal([true, true, false], toggled!.Held);
        await run.Slots.ToggleHoldAsync(Ann, offer.OfferId, 1);
        RigPairOfCherries(run);
        var respin = await run.Slots.RespinAsync(Ann, offer.OfferId);

        Assert.Equal(SlotsStatus.Ok, respin.Status);
        Assert.Equal(20, respin.Payout);
        Assert.Equal(Start - 10 + 20, Balance(Ann));
        Assert.Empty(_s.Store.Games);
        Assert.Equal(SlotsStatus.NoHold, (await run.Slots.RespinAsync(Ann, offer.OfferId)).Status);

        run = await RestartAsync(run, gracefully: false);

        Assert.Equal(SlotsStatus.NoHold, (await run.Slots.RespinAsync(Ann, offer.OfferId)).Status);
        Assert.Equal(Start - 10 + 20, Balance(Ann));
    }

    [Fact]
    public async Task A_restored_offer_keeps_its_expiry()
    {
        var run = await _s.StartAsync();
        var offer = await SpinForOfferAsync(run, Ann);
        _s.Clock.Advance(TimeSpan.FromMinutes(4));

        run = await RestartAsync(run, gracefully: true);
        _s.Clock.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(59));

        Assert.NotNull(await run.Slots.ToggleHoldAsync(Ann, offer.OfferId, 0));
        _s.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(await run.Slots.ToggleHoldAsync(Ann, offer.OfferId, 0));
        Assert.Equal(SlotsStatus.NoHold, (await run.Slots.RespinAsync(Ann, offer.OfferId)).Status);
    }

    [Fact]
    public async Task An_offer_lost_between_its_deletion_and_its_payment_is_not_paid_twice()
    {
        var run = await _s.StartAsync();
        var offer = await SpinForOfferAsync(run, Ann);
        RigPairOfCherries(run);
        await run.Slots.ToggleHoldAsync(Ann, offer.OfferId, 0);
        _s.Database.Repo.FailAdjust = true;

        var respin = await run.Slots.RespinAsync(Ann, offer.OfferId);

        // The saved offer was deleted first; the payment then failed, as a crash would have stopped it.
        Assert.Equal(SlotsStatus.Failed, respin.Status);
        Assert.Empty(_s.Store.Games);
        _s.Database.Repo.FailAdjust = false;

        run = await RestartAsync(run, gracefully: false);

        Assert.Equal(SlotsStatus.NoHold, (await run.Slots.RespinAsync(Ann, offer.OfferId)).Status);
        Assert.Equal(Start - 10, Balance(Ann));
    }

    [Fact]
    public async Task An_offer_whose_saved_copy_cannot_be_deleted_is_not_spent()
    {
        var run = await _s.StartAsync();
        var offer = await SpinForOfferAsync(run, Ann);
        await run.Slots.ToggleHoldAsync(Ann, offer.OfferId, 0);
        _s.Store.FailDeletes = true;

        var refused = await run.Slots.RespinAsync(Ann, offer.OfferId);

        Assert.Equal(SlotsStatus.Failed, refused.Status);
        Assert.Equal(Start - 10, Balance(Ann));
        _s.Store.FailDeletes = false;
        RigPairOfCherries(run);
        Assert.Equal(20, (await run.Slots.RespinAsync(Ann, offer.OfferId)).Payout);
    }

    [Fact]
    public async Task An_expired_offer_is_dropped_at_the_restore_and_its_row_deleted()
    {
        var run = await _s.StartAsync();
        var offer = await SpinForOfferAsync(run, Ann);
        _s.Clock.Advance(TimeSpan.FromMinutes(11));

        run = await RestartAsync(run, gracefully: false);

        Assert.Empty(_s.Store.Games);
        Assert.Equal(SlotsStatus.NoHold, (await run.Slots.RespinAsync(Ann, offer.OfferId)).Status);
        Assert.True(Logged("it lapsed"));
    }

    [Fact]
    public async Task New_offer_ids_never_repeat_a_restored_one()
    {
        var run = await _s.StartAsync();
        var first = await SpinForOfferAsync(run, Ann);
        var second = await SpinForOfferAsync(run, Bob);
        _s.Clock.Advance(TimeSpan.FromMinutes(11));
        var third = await SpinForOfferAsync(run, Bob);
        Assert.Equal(new long[] { 1, 2, 3 }, new[] { first.OfferId, second.OfferId, third.OfferId });

        run = await RestartAsync(run, gracefully: true);
        var next = await SpinForOfferAsync(run, Ann);

        Assert.Equal(4, next.OfferId);
        Assert.NotNull(await run.Slots.ToggleHoldAsync(Bob, third.OfferId, 0));
    }

    [Fact]
    public async Task A_new_spin_ends_the_saved_offer_too()
    {
        var run = await _s.StartAsync();
        var offer = await SpinForOfferAsync(run, Ann);
        run.SlotRandom.Enqueue(StopOf(0, SlotSymbol.Cherry), StopOf(1, SlotSymbol.Cherry), StopOf(2, SlotSymbol.Cherry)); // a win, no new offer
        await run.Slots.SpinAsync(Ann, 10);

        Assert.Empty(_s.Store.Games);
        run = await RestartAsync(run, gracefully: false);

        Assert.Equal(SlotsStatus.NoHold, (await run.Slots.RespinAsync(Ann, offer.OfferId)).Status);
    }

    [Fact]
    public async Task A_corrupt_offer_is_dropped_and_the_others_are_restored()
    {
        var run = await _s.StartAsync();
        var ann = await SpinForOfferAsync(run, Ann);
        var bob = await SpinForOfferAsync(run, Bob);
        _s.Store.Games[GameKeys.SlotsOffer(Ann)] = _s.Store.Games[GameKeys.SlotsOffer(Ann)] with { State = [9, 9, 9] };

        run = await RestartAsync(run, gracefully: false);

        Assert.Equal(SlotsStatus.NoHold, (await run.Slots.RespinAsync(Ann, ann.OfferId)).Status);
        Assert.NotNull(await run.Slots.ToggleHoldAsync(Bob, bob.OfferId, 0));
        Assert.Equal([GameKeys.SlotsOffer(Bob)], [.. _s.Store.Games.Keys]);
        Assert.True(Logged($"dropped the saved game {GameKeys.SlotsOffer(Ann)}"));
    }

    [Fact]
    public async Task A_saved_offer_holds_no_card_or_symbol_in_clear_and_a_slots_bet_in_play_is_still_given_back()
    {
        var run = await _s.StartAsync();
        await SpinForOfferAsync(run, Ann);
        var stored = System.Text.Encoding.UTF8.GetString(_s.Store.Games[GameKeys.SlotsOffer(Ann)].State);
        Assert.DoesNotContain("Cherry", stored);
        _s.Store.Hold("1", StakeKeys.Slots("1"), 10); // a spin the crash interrupted

        run = await RestartAsync(run, gracefully: false);

        Assert.Empty(_s.Store.Stakes);
        Assert.Equal(Start - 10 + 10, Balance(Ann));
        Assert.NotNull(await run.Slots.ToggleHoldAsync(Ann, 1, 0));
    }

    [Fact]
    public async Task A_stopped_slots_service_refuses_spins_toggles_and_respins()
    {
        var run = await _s.StartAsync();
        var offer = await SpinForOfferAsync(run, Ann);

        await run.Slots.StopAsync();

        Assert.Equal(SlotsStatus.Failed, (await run.Slots.SpinAsync(Ann, 10)).Status);
        Assert.Equal(SlotsStatus.Failed, (await run.Slots.RespinAsync(Ann, offer.OfferId)).Status);
        Assert.Null(await run.Slots.ToggleHoldAsync(Ann, offer.OfferId, 0));
        Assert.Equal(Start - 10, Balance(Ann));
        Assert.Single(_s.Store.Games);
    }

    #endregion
}
