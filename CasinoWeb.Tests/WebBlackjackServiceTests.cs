using CasinoWeb.Data;
using CasinoWeb.Games;
using DiscordBot.Domain;
using DiscordBot.Services.Fun.Casino;
using DiscordBot.Services.Logging;
using DiscordBot.Settings;
using Microsoft.AspNetCore.DataProtection;
using static CasinoWeb.Tests.RiggedBlackjack;

namespace CasinoWeb.Tests;

public sealed class WebBlackjackServiceTests
{
    private const ulong Player = 4242;
    private const string PlayerId = "4242";
    private const long Start = 1000;

    private readonly FakeCasinoDatabase _database = new();
    private readonly RecordingLoggingService _logging = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly Queue<Card[]> _decks = new();
    private readonly BotSettings _settings = new() { Casino = new CasinoSettings { StartingTokens = Start, GameTimeoutMinutes = 5 } };
    private readonly FakeWebCasinoStore _store;
    private readonly GameSaves _saves;
    private readonly WebBlackjackService _blackjack;

    public WebBlackjackServiceTests()
    {
        _store = new FakeWebCasinoStore(_database.Repo);
        var casino = new CasinoService(_database, _logging, _settings);
        _saves = new GameSaves(_store, new EphemeralDataProtectionProvider());
        _blackjack = new WebBlackjackService(casino, _store, _saves, _settings, _logging, _clock, () => new RiggedBlackjack(_decks.Dequeue()));
    }

    private long Balance => _database.Repo.Users[PlayerId].Tokens;

    private List<TokenTransaction> GameTransactions => _database.Repo.Transactions.Where(t => t.Kind == TransactionKind.Game).ToList();

    private void SetBalance(long tokens) => _database.Repo.Users[PlayerId] = new CasinoUser { UserID = PlayerId, Tokens = tokens };

    /// <summary>Deals a hand from these cards: player, dealer, player, dealer, then the draws.</summary>
    private Task<BlackjackPlay> DealAsync(long bet, params int[] cards)
    {
        _decks.Enqueue(Cards(cards));
        return _blackjack.DealAsync(Player, bet);
    }

    #region Reserving bets (AC6)

    [Fact]
    public async Task A_deal_takes_the_bet_from_the_balance_before_the_hand_is_played()
    {
        var play = await DealAsync(100, 10, 10, 9, 7);

        Assert.Equal(BlackjackStatus.Ok, play.Status);
        Assert.Equal(Start - 100, Balance);
        Assert.Equal(Start - 100, play.Balance);
        Assert.False(play.Hand!.IsFinished);
        Assert.Equal(100, play.Hand.Bet);
        Assert.Empty(GameTransactions);
        Assert.Contains(_logging.Lines, l => l.Message.Contains($"reserved 100 tokens for user {Player}, hand {play.Hand.HandId}"));
    }

    [Fact]
    public async Task A_deal_above_the_balance_is_refused_and_changes_nothing()
    {
        SetBalance(50);

        var play = await DealAsync(100, 10, 10, 9, 7);

        Assert.Equal(BlackjackStatus.InsufficientTokens, play.Status);
        Assert.Equal(50, Balance);
        Assert.Null(await _blackjack.GetOpenHandAsync(Player, 50));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public async Task A_bet_below_one_token_is_refused(long bet)
    {
        var play = await _blackjack.DealAsync(Player, bet);

        Assert.Equal(BlackjackStatus.InvalidBet, play.Status);
        Assert.Empty(_database.Repo.Users);
    }

    [Fact]
    public async Task A_second_deal_while_a_hand_is_open_returns_that_hand_without_a_second_bet()
    {
        var first = await DealAsync(100, 10, 10, 9, 7);

        var second = await DealAsync(100, 10, 10, 9, 7);

        Assert.Equal(BlackjackStatus.HandInProgress, second.Status);
        Assert.Equal(first.Hand!.HandId, second.Hand!.HandId);
        Assert.Equal(Start - 100, Balance);
    }

    [Fact]
    public async Task A_double_down_takes_a_second_bet_and_doubles_the_stake()
    {
        // 5 + 6 = 11, doubled on a 10 for 21 against the dealer's 17.
        await DealAsync(100, 5, 10, 6, 7, 10);

        var play = await _blackjack.ActAsync(Player, BlackjackPlayerAction.DoubleDown);

        Assert.Equal(BlackjackStatus.Ok, play.Status);
        Assert.True(play.Hand!.IsFinished);
        Assert.Equal(200, play.Hand.Bet);
        Assert.Equal(GamePlayerResult.Won, play.Hand.Result);
        Assert.Equal(400, play.Hand.Credited);
        Assert.Equal(Start + 200, Balance);
        Assert.Equal(200, Assert.Single(GameTransactions).Amount);
    }

    [Fact]
    public async Task A_double_down_the_balance_cannot_cover_is_refused_and_the_hand_goes_on()
    {
        SetBalance(150);
        var deal = await DealAsync(100, 5, 10, 6, 7, 10);
        Assert.DoesNotContain(BlackjackPlayerAction.DoubleDown, deal.Hand!.Allowed);

        var play = await _blackjack.ActAsync(Player, BlackjackPlayerAction.DoubleDown);

        Assert.Equal(BlackjackStatus.InsufficientTokens, play.Status);
        Assert.Equal(50, Balance);
        Assert.False(play.Hand!.IsFinished);
        Assert.Equal(100, play.Hand.Bet);
        Assert.Equal(2, play.Hand.PlayerCards.Count);
    }

    [Fact]
    public async Task A_double_down_is_offered_when_the_balance_covers_it()
    {
        var deal = await DealAsync(100, 5, 10, 6, 7);

        Assert.Equal([BlackjackPlayerAction.Hit, BlackjackPlayerAction.Stand, BlackjackPlayerAction.DoubleDown], deal.Hand!.Allowed);
    }

    #endregion

    #region Settling hands (AC7)

    [Fact]
    public async Task A_win_credits_twice_the_bet_and_records_the_win()
    {
        await DealAsync(100, 10, 10, 9, 7);

        var play = await _blackjack.ActAsync(Player, BlackjackPlayerAction.Stand);

        Assert.Equal(GamePlayerResult.Won, play.Hand!.Result);
        Assert.Equal(200, play.Hand.Credited);
        Assert.Equal(100, play.Hand.Net);
        Assert.Equal(Start + 100, Balance);
        Assert.Equal(Start + 100, play.Balance);
        var transaction = Assert.Single(GameTransactions);
        Assert.Equal(100, transaction.Amount);
        Assert.Equal("Blackjack", transaction.Details!["game"]);
    }

    [Fact]
    public async Task A_lost_double_down_loses_both_bets()
    {
        // 5 + 6 doubled on a 2 is 13 against the dealer's 17.
        await DealAsync(100, 5, 10, 6, 7, 2);

        var play = await _blackjack.ActAsync(Player, BlackjackPlayerAction.DoubleDown);

        Assert.Equal(GamePlayerResult.Lost, play.Hand!.Result);
        Assert.Equal(0, play.Hand.Credited);
        Assert.Equal(Start - 200, Balance);
        Assert.Equal(-200, Assert.Single(GameTransactions).Amount);
    }

    [Fact]
    public async Task A_settlement_that_fails_ends_the_hand_and_logs_what_is_owed()
    {
        await DealAsync(100, 10, 10, 9, 7);
        _database.Repo.FailAdjust = true;

        var play = await _blackjack.ActAsync(Player, BlackjackPlayerAction.Stand);

        Assert.Equal(BlackjackStatus.Failed, play.Status);
        Assert.Null(await _blackjack.GetOpenHandAsync(Player, Balance));
        Assert.Empty(GameTransactions);
        Assert.Contains(_logging.Lines, l => l.Severity == ExtendedLogSeverity.Error && l.Message.Contains("owed 200 tokens"));
    }

    [Fact]
    public async Task A_tie_gives_the_bet_back_and_records_zero()
    {
        await DealAsync(100, 10, 10, 7, 7);

        var play = await _blackjack.ActAsync(Player, BlackjackPlayerAction.Stand);

        Assert.Equal(GamePlayerResult.Tie, play.Hand!.Result);
        Assert.Equal(100, play.Hand.Credited);
        Assert.Equal(Start, Balance);
        Assert.Equal(0, Assert.Single(GameTransactions).Amount);
    }

    [Fact]
    public async Task A_bust_loses_the_bet_and_records_the_loss()
    {
        await DealAsync(100, 10, 10, 6, 7, 10);

        var play = await _blackjack.ActAsync(Player, BlackjackPlayerAction.Hit);

        Assert.True(play.Hand!.IsFinished);
        Assert.Equal(GamePlayerResult.Lost, play.Hand.Result);
        Assert.Equal(0, play.Hand.Credited);
        Assert.Equal(26, play.Hand.PlayerValue);
        Assert.Equal(Start - 100, Balance);
        Assert.Equal(-100, Assert.Single(GameTransactions).Amount);
    }

    [Fact]
    public async Task A_blackjack_on_the_deal_settles_at_once()
    {
        var play = await DealAsync(100, 1, 10, 13, 7);

        Assert.True(play.Hand!.IsFinished);
        Assert.Equal(GamePlayerResult.Won, play.Hand.Result);
        Assert.Empty(play.Hand.Allowed);
        Assert.Equal(Start + 100, Balance);
        Assert.Null(await _blackjack.GetOpenHandAsync(Player, Balance));
    }

    [Fact]
    public async Task The_dealers_second_card_stays_hidden_until_the_hand_ends()
    {
        var deal = await DealAsync(100, 10, 10, 9, 7);
        Assert.Equal(Cards(10), deal.Hand!.DealerCards);
        Assert.Equal(10, deal.Hand.DealerValue);

        var end = await _blackjack.ActAsync(Player, BlackjackPlayerAction.Stand);

        Assert.Equal(Cards(10, 7), end.Hand!.DealerCards);
        Assert.Equal(17, end.Hand.DealerValue);
    }

    [Fact]
    public async Task The_dealer_draws_below_17()
    {
        // The dealer holds 10 + 5 and draws a 4 for 19, beating the player's 18.
        await DealAsync(100, 10, 10, 8, 5, 4);

        var play = await _blackjack.ActAsync(Player, BlackjackPlayerAction.Stand);

        Assert.Equal(Cards(10, 5, 4), play.Hand!.DealerCards);
        Assert.Equal(GamePlayerResult.Lost, play.Hand.Result);
        Assert.Equal(Start - 100, Balance);
    }

    [Fact]
    public async Task An_action_without_an_open_hand_is_refused()
    {
        var play = await _blackjack.ActAsync(Player, BlackjackPlayerAction.Hit);

        Assert.Equal(BlackjackStatus.NoHand, play.Status);
    }

    [Fact]
    public async Task A_finished_hand_takes_no_more_actions_and_a_new_deal_starts_a_new_hand()
    {
        var first = await DealAsync(100, 10, 10, 9, 7);
        await _blackjack.ActAsync(Player, BlackjackPlayerAction.Stand);

        Assert.Equal(BlackjackStatus.NoHand, (await _blackjack.ActAsync(Player, BlackjackPlayerAction.Hit)).Status);
        var next = await DealAsync(100, 10, 10, 9, 7);
        Assert.Equal(BlackjackStatus.Ok, next.Status);
        Assert.NotEqual(first.Hand!.HandId, next.Hand!.HandId);
    }

    #endregion

    #region Bets in play (AC1)

    private string HandKey(BlackjackPlay play) => $"blackjack:{play.Hand!.HandId}";

    [Fact]
    public async Task A_deal_records_the_bet_as_the_bet_in_play_of_the_hand()
    {
        var play = await DealAsync(100, 10, 10, 9, 7);

        Assert.Equal([new Stake(HandKey(play), PlayerId, 100)], _store.Stakes);
    }

    [Fact]
    public async Task A_refused_deal_leaves_no_bet_in_play()
    {
        SetBalance(50);

        await DealAsync(100, 10, 10, 9, 7);

        Assert.Empty(_store.Stakes);
    }

    [Fact]
    public async Task A_double_down_adds_a_second_bet_to_the_bet_in_play_of_the_hand()
    {
        // 5 + 6 = 11, doubled on a 10 for 21. The settlement fails, so the bet in play is still there to be seen.
        var deal = await DealAsync(100, 5, 10, 6, 7, 10);
        _database.Repo.FailAdjust = true;

        await _blackjack.ActAsync(Player, BlackjackPlayerAction.DoubleDown);

        Assert.Equal([new Stake(HandKey(deal), PlayerId, 200)], _store.Stakes);
    }

    [Fact]
    public async Task A_double_down_that_wins_deletes_the_bet_in_play_when_it_pays()
    {
        await DealAsync(100, 5, 10, 6, 7, 10);

        await _blackjack.ActAsync(Player, BlackjackPlayerAction.DoubleDown);

        Assert.Empty(_store.Stakes);
        Assert.Equal(Start + 200, Balance);
    }

    [Fact]
    public async Task A_refused_double_down_leaves_the_bet_as_it_was()
    {
        SetBalance(150);
        var deal = await DealAsync(100, 5, 10, 6, 7, 10);

        await _blackjack.ActAsync(Player, BlackjackPlayerAction.DoubleDown);

        Assert.Equal([new Stake(HandKey(deal), PlayerId, 100)], _store.Stakes);
    }

    [Fact]
    public async Task A_blackjack_on_the_deal_leaves_no_bet_in_play()
    {
        await DealAsync(100, 1, 10, 13, 7);

        Assert.Empty(_store.Stakes);
    }

    [Fact]
    public async Task A_settlement_that_fails_keeps_the_bet_in_play_so_the_next_start_gives_it_back()
    {
        var deal = await DealAsync(100, 10, 10, 9, 7);
        _database.Repo.FailAdjust = true;

        await _blackjack.ActAsync(Player, BlackjackPlayerAction.Stand);

        Assert.Equal([new Stake(HandKey(deal), PlayerId, 100)], _store.Stakes);
    }

    [Fact]
    public async Task A_bet_left_in_play_by_an_earlier_hand_with_the_same_key_is_given_back_not_lost_with_this_settlement()
    {
        var deal = await DealAsync(100, 10, 10, 9, 7);
        _store.Hold(PlayerId, HandKey(deal), 40); // what a failed give-back of an earlier hand left

        await _blackjack.ActAsync(Player, BlackjackPlayerAction.Stand);

        // 19 beats the dealer's 17: the bet and the win come back, and so do the 40.
        Assert.Equal(Start - 100 + 200 + 40, Balance);
        Assert.Empty(_store.Stakes);
        Assert.Equal(100, Assert.Single(GameTransactions).Amount);
        Assert.Contains(_logging.Lines, l => l.Message.Contains($"gave back 40 tokens left in play from an earlier game to user {Player}, hand {deal.Hand!.HandId}"));
    }

    [Fact]
    public async Task A_bet_that_is_already_gone_is_not_paid_a_second_time()
    {
        var deal = await DealAsync(100, 10, 10, 9, 7);
        // The start-up recovery of a restart gave the bet back while this process still held the hand.
        Assert.Equal(100, await _store.GiveBackAsync(PlayerId, HandKey(deal)));

        var play = await _blackjack.ActAsync(Player, BlackjackPlayerAction.Hit);
        play = play.Hand is { IsFinished: false } ? await _blackjack.ActAsync(Player, BlackjackPlayerAction.Stand) : play;

        Assert.Equal(BlackjackStatus.Failed, play.Status);
        Assert.Equal(Start, Balance);
        Assert.Empty(GameTransactions);
        Assert.Contains(_logging.Lines, l => l.Message.Contains("no bet in play to settle hand"));
    }

    [Fact]
    public async Task Stopping_keeps_the_bets_in_play()
    {
        var deal = await DealAsync(100, 10, 10, 9, 7);

        await _blackjack.StopAsync();

        Assert.Equal([new Stake(HandKey(deal), PlayerId, 100)], _store.Stakes);
    }

    #endregion

    #region Idle hands and shutdown (AC8)

    [Fact]
    public async Task A_hand_left_idle_for_the_timeout_stands_and_settles()
    {
        await DealAsync(100, 10, 10, 9, 7);
        _clock.Advance(TimeSpan.FromMinutes(5));

        await _blackjack.SweepIdleHandsAsync();

        Assert.Null(await _blackjack.GetOpenHandAsync(Player, Balance));
        Assert.Equal(Start + 100, Balance);
        Assert.Equal(100, Assert.Single(GameTransactions).Amount);
        Assert.Equal(BlackjackStatus.NoHand, (await _blackjack.ActAsync(Player, BlackjackPlayerAction.Hit)).Status);
    }

    [Fact]
    public async Task An_action_restarts_the_idle_timer()
    {
        await DealAsync(100, 10, 10, 2, 7, 2);
        _clock.Advance(TimeSpan.FromMinutes(4));
        await _blackjack.ActAsync(Player, BlackjackPlayerAction.Hit);
        _clock.Advance(TimeSpan.FromMinutes(4));

        await _blackjack.SweepIdleHandsAsync();

        Assert.NotNull(await _blackjack.GetOpenHandAsync(Player, Balance));
        Assert.Equal(Start - 100, Balance);
        Assert.Empty(GameTransactions);
    }

    [Fact]
    public async Task Stopping_refuses_new_deals_and_actions_and_gives_nothing_back()
    {
        var deal = await DealAsync(100, 10, 10, 9, 7);
        const ulong other = 99;
        _database.Repo.Users["99"] = new CasinoUser { UserID = "99", Tokens = 500 };
        _decks.Enqueue(Cards(10, 10, 9, 7));
        await _blackjack.DealAsync(other, 200);

        await _blackjack.StopAsync();

        Assert.Equal(Start - 100, Balance);
        Assert.Equal(300, _database.Repo.Users["99"].Tokens);
        Assert.Empty(GameTransactions);
        Assert.Equal(2, _store.Stakes.Count);
        Assert.Equal(2, _store.Games.Count);
        // The hand is still there to be read, but nothing changes it.
        Assert.Equal(deal.Hand!.HandId, (await _blackjack.GetOpenHandAsync(Player, Balance))!.HandId);
        Assert.Equal(BlackjackStatus.Failed, (await _blackjack.ActAsync(Player, BlackjackPlayerAction.Stand)).Status);
        Assert.Equal(BlackjackStatus.HandInProgress, (await DealAsync(100, 10, 10, 9, 7)).Status);
        Assert.Equal(BlackjackStatus.Failed, (await _blackjack.DealAsync(1, 100)).Status);
        Assert.Equal(Start - 100, Balance);
    }

    [Fact]
    public async Task A_stopped_service_leaves_idle_hands_alone()
    {
        await DealAsync(100, 10, 10, 9, 7);
        await _blackjack.StopAsync();
        _clock.Advance(TimeSpan.FromMinutes(30));

        await _blackjack.SweepIdleHandsAsync();

        Assert.NotNull(await _blackjack.GetOpenHandAsync(Player, Balance));
        Assert.Empty(GameTransactions);
    }

    [Fact]
    public async Task Stopping_waits_for_an_action_under_way()
    {
        var deal = await DealAsync(100, 10, 10, 9, 7);
        var inside = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _store.BeforeSettle = () =>
        {
            inside.SetResult();
            release.Task.Wait();
        };
        var standing = Task.Run(() => _blackjack.ActAsync(Player, BlackjackPlayerAction.Stand));
        await inside.Task;

        var stopping = _blackjack.StopAsync();

        Assert.False(stopping.IsCompleted);
        release.SetResult();
        Assert.Equal(BlackjackStatus.Ok, (await standing).Status);
        await stopping;
        Assert.Empty(_store.Stakes);
        Assert.Equal(Start + 100, Balance);
        Assert.DoesNotContain(_store.Games.Keys, key => key == $"blackjack:{deal.Hand!.HandId}");
    }

    [Fact]
    public async Task The_background_service_stops_the_hands_without_giving_the_bets_back_when_the_server_stops()
    {
        await DealAsync(100, 10, 10, 9, 7);
        var sweeper = new BlackjackSweeper(_blackjack, Microsoft.Extensions.Logging.Abstractions.NullLogger<BlackjackSweeper>.Instance);
        await sweeper.StartAsync(CancellationToken.None);

        await sweeper.StopAsync(CancellationToken.None);

        Assert.Equal(Start - 100, Balance);
        Assert.Single(_store.Stakes);
        Assert.NotNull(await _blackjack.GetOpenHandAsync(Player, Balance));
        Assert.Equal(BlackjackStatus.Failed, (await _blackjack.ActAsync(Player, BlackjackPlayerAction.Stand)).Status);
    }

    #endregion

    #region Saved hands (AC9, AC11)

    private BlackjackSave SavedHand(BlackjackPlay play) => _saves.Read<BlackjackSave>(_store.Games[HandKey(play)].State);

    [Fact]
    public async Task A_deal_saves_the_hand_with_its_deck_and_no_action_yet()
    {
        var play = await DealAsync(100, 5, 10, 6, 7, 10);

        var save = SavedHand(play);

        Assert.Equal(play.Hand!.HandId, save.HandId);
        Assert.Equal((Player, 100), (save.UserId, save.Bet));
        Assert.Equal(Cards(5, 10, 6, 7, 10).Select(c => c.Value), save.Deck.Select(c => c.Value));
        Assert.Empty(save.Actions);
    }

    [Fact]
    public async Task A_saved_hand_shows_no_card_in_the_database()
    {
        var play = await DealAsync(100, 5, 10, 6, 7, 10);

        var stored = System.Text.Encoding.UTF8.GetString(_store.Games[HandKey(play)].State);

        Assert.DoesNotContain("Spades", stored);
        Assert.DoesNotContain("Suit", stored);
    }

    [Fact]
    public async Task Every_action_that_keeps_the_hand_open_saves_it_again()
    {
        var play = await DealAsync(100, 2, 10, 3, 7, 2, 2);
        var savedAt = _clock.GetUtcNow();
        _clock.Advance(TimeSpan.FromSeconds(30));

        await _blackjack.ActAsync(Player, BlackjackPlayerAction.Hit);
        await _blackjack.ActAsync(Player, BlackjackPlayerAction.Hit);

        Assert.Equal([BlackjackPlayerAction.Hit, BlackjackPlayerAction.Hit], SavedHand(play).Actions);
        Assert.Equal(savedAt + TimeSpan.FromSeconds(30), _store.Games[HandKey(play)].UpdatedAt);
    }

    [Fact]
    public async Task A_double_down_is_saved_after_its_second_bet_is_taken()
    {
        // 5 + 6 doubled on a 10 wins; the settlement fails, so the hand stays saved for the next start.
        var deal = await DealAsync(100, 5, 10, 6, 7, 10);
        _database.Repo.FailAdjust = true;

        await _blackjack.ActAsync(Player, BlackjackPlayerAction.DoubleDown);

        Assert.Equal([BlackjackPlayerAction.DoubleDown], SavedHand(deal).Actions);
        Assert.Equal(200, Assert.Single(_store.Stakes).Amount);
    }

    [Fact]
    public async Task A_finished_hand_deletes_its_save()
    {
        await DealAsync(100, 10, 10, 9, 7);

        await _blackjack.ActAsync(Player, BlackjackPlayerAction.Stand);

        Assert.Empty(_store.Games);
    }

    [Fact]
    public async Task A_blackjack_on_the_deal_is_saved_before_it_is_paid_and_the_save_goes_once_paid()
    {
        var savedWhenPaying = false;
        _store.BeforeSettle = () => savedWhenPaying = _store.Games.Count == 1;

        await DealAsync(100, 1, 10, 13, 7);

        Assert.True(savedWhenPaying);
        Assert.Empty(_store.Games);
        Assert.Equal(Start + 100, Balance);
    }

    [Fact]
    public async Task A_blackjack_on_the_deal_whose_save_fails_is_still_paid()
    {
        _store.FailSaves = true;

        var play = await DealAsync(100, 1, 10, 13, 7);

        // The hand ends in the same call, and its bet in play makes the payment happen once: nothing is lost by paying.
        Assert.Equal(BlackjackStatus.Ok, play.Status);
        Assert.Equal(Start + 100, Balance);
        Assert.Empty(_store.Stakes);
        Assert.Contains(_logging.Lines, l => l.Severity == ExtendedLogSeverity.Error && l.Message.Contains("ERROR saving hand"));
    }

    [Fact]
    public async Task A_save_that_fails_does_not_stop_the_hand_and_the_next_change_saves_it_whole()
    {
        _store.FailSaves = true;
        var play = await DealAsync(100, 2, 10, 3, 7, 2, 2);
        Assert.Equal(BlackjackStatus.Ok, play.Status);
        Assert.Empty(_store.Games);
        await _blackjack.ActAsync(Player, BlackjackPlayerAction.Hit);
        _store.FailSaves = false;

        await _blackjack.ActAsync(Player, BlackjackPlayerAction.Hit);

        Assert.Equal([BlackjackPlayerAction.Hit, BlackjackPlayerAction.Hit], SavedHand(play).Actions);
    }

    [Fact]
    public async Task A_settlement_that_fails_keeps_the_saved_hand_for_the_next_start_to_pay()
    {
        var deal = await DealAsync(100, 10, 10, 9, 7);
        _database.Repo.FailAdjust = true;

        await _blackjack.ActAsync(Player, BlackjackPlayerAction.Stand);

        Assert.Equal([BlackjackPlayerAction.Stand], SavedHand(deal).Actions);
    }

    [Fact]
    public async Task A_failed_settlement_of_a_saved_hand_says_the_next_start_pays_it()
    {
        await DealAsync(100, 10, 10, 9, 7);
        _database.Repo.FailAdjust = true;

        await _blackjack.ActAsync(Player, BlackjackPlayerAction.Stand);

        Assert.Contains(_logging.Lines, l => l.Severity == ExtendedLogSeverity.Error
            && l.Message.Contains("the hand stays saved: the next start pays it from the save (200 tokens)")
            && l.Message.Contains("100 tokens above the bet"));
    }

    [Fact]
    public async Task A_failed_settlement_of_an_unsaved_hand_says_only_the_bet_comes_back_and_what_to_credit()
    {
        _store.FailSaves = true;
        await DealAsync(100, 10, 10, 9, 7);
        _database.Repo.FailAdjust = true;

        await _blackjack.ActAsync(Player, BlackjackPlayerAction.Stand);

        Assert.Contains(_logging.Lines, l => l.Severity == ExtendedLogSeverity.Error
            && l.Message.Contains("the hand is not saved: the next start gives the bet of 100 tokens back only, so credit the 100 tokens of winnings"));
    }

    [Fact]
    public async Task A_hand_whose_bet_is_gone_deletes_its_save_unpaid()
    {
        var deal = await DealAsync(100, 10, 10, 9, 7);
        await _store.GiveBackAsync(PlayerId, HandKey(deal));

        await _blackjack.ActAsync(Player, BlackjackPlayerAction.Stand);

        Assert.Empty(_store.Games);
    }

    [Fact]
    public async Task An_idle_hand_is_saved_as_stood_before_it_is_paid()
    {
        var deal = await DealAsync(100, 10, 10, 9, 7);
        var actions = new List<BlackjackPlayerAction>();
        _store.BeforeSettle = () => actions.AddRange(SavedHand(deal).Actions);
        _clock.Advance(TimeSpan.FromMinutes(5));

        await _blackjack.SweepIdleHandsAsync();

        Assert.Equal([BlackjackPlayerAction.Stand], actions);
    }

    #endregion
}
