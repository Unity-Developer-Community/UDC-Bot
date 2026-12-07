using CasinoWeb.Games.Rps;

namespace CasinoWeb.Tests.Tables;

/// <summary>The pure rules of a Rock Paper Scissors hand (AC11): no tokens, no clock.</summary>
public sealed class RpsHandTests
{
    [Theory]
    [InlineData(RpsChoice.Rock, RpsChoice.Scissors, true)]
    [InlineData(RpsChoice.Paper, RpsChoice.Rock, true)]
    [InlineData(RpsChoice.Scissors, RpsChoice.Paper, true)]
    [InlineData(RpsChoice.Scissors, RpsChoice.Rock, false)]
    [InlineData(RpsChoice.Rock, RpsChoice.Paper, false)]
    [InlineData(RpsChoice.Paper, RpsChoice.Scissors, false)]
    [InlineData(RpsChoice.Rock, RpsChoice.Rock, false)]
    public void Each_choice_beats_exactly_one_other(RpsChoice choice, RpsChoice other, bool beats)
    {
        Assert.Equal(beats, RpsHand.Beats(choice, other));
    }

    [Fact]
    public void The_seats_choose_one_after_the_other_starting_with_the_first_chooser()
    {
        var hand = new RpsHand(1, 0, 10);

        Assert.Equal(1, hand.CurrentSeat);
        Assert.False(hand.Choose(0, RpsChoice.Rock));
        Assert.True(hand.Choose(1, RpsChoice.Paper));
        Assert.Equal(0, hand.CurrentSeat);
        Assert.False(hand.Choose(1, RpsChoice.Rock));
        Assert.False(hand.IsComplete);
        Assert.False(hand.Revealed);
        Assert.Null(hand.Winnings);
        Assert.Null(hand.OutcomeOf(1));

        Assert.True(hand.Choose(0, RpsChoice.Rock));
        Assert.True(hand.IsComplete);
        Assert.True(hand.Revealed);
        Assert.Null(hand.CurrentSeat);
        Assert.False(hand.Choose(0, RpsChoice.Paper));
    }

    [Fact]
    public void The_winner_is_credited_both_bets_and_the_loser_nothing()
    {
        var hand = new RpsHand(0, 1, 10);
        hand.Choose(0, RpsChoice.Rock);
        hand.Choose(1, RpsChoice.Scissors);

        Assert.Equal((RpsOutcome.Win, RpsOutcome.Loss), (hand.OutcomeOf(0)!.Value, hand.OutcomeOf(1)!.Value));
        Assert.Equal(new Dictionary<int, long> { [0] = 20, [1] = 0 }, hand.Winnings);
    }

    [Fact]
    public void A_tie_gives_each_seat_its_bet_back()
    {
        var hand = new RpsHand(0, 1, 10);
        hand.Choose(0, RpsChoice.Paper);
        hand.Choose(1, RpsChoice.Paper);

        Assert.Equal((RpsOutcome.Tie, RpsOutcome.Tie), (hand.OutcomeOf(0)!.Value, hand.OutcomeOf(1)!.Value));
        Assert.Equal(new Dictionary<int, long> { [0] = 10, [1] = 10 }, hand.Winnings);
    }

    [Fact]
    public void A_seat_that_forfeits_loses_at_once_whoever_chose_and_the_choices_are_not_revealed()
    {
        var hand = new RpsHand(0, 1, 10);
        hand.Choose(0, RpsChoice.Rock);

        Assert.True(hand.Forfeit(0));

        Assert.True(hand.IsComplete);
        Assert.False(hand.Revealed);
        Assert.Equal(0, hand.ForfeitedSeat);
        Assert.Equal(new Dictionary<int, long> { [0] = 0, [1] = 20 }, hand.Winnings);
        Assert.False(hand.Forfeit(1));
        Assert.False(hand.Forfeit(0));
    }

    [Fact]
    public void A_seat_that_is_not_in_the_hand_cannot_forfeit()
    {
        var hand = new RpsHand(0, 1, 10);

        Assert.False(hand.Forfeit(5));
        Assert.False(hand.IsComplete);
        Assert.Null(hand.OutcomeOf(5));
    }

    [Fact]
    public void A_hand_needs_two_different_seats_and_a_bet()
    {
        Assert.Throws<ArgumentException>(() => new RpsHand(1, 1, 10));
        Assert.Throws<ArgumentException>(() => new RpsHand(0, 1, 0));
    }
}
