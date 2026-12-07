namespace CasinoWeb.Games.Rps;

public enum RpsChoice
{
    Rock,
    Paper,
    Scissors,
}

/// <summary>How a hand ended for one seat.</summary>
public enum RpsOutcome
{
    Win,
    Tie,
    Loss,
}

/// <summary>
/// The rules of one Rock Paper Scissors hand between two seats. It knows nothing of tokens, balances or time: the caller plays
/// the choices in, and credits <see cref="Winnings"/> at the end. The seats choose one after the other (the first chooser is the
/// caller's to name), so no turn is ever simultaneous. A seat that forfeits (it left, or let its turn run out) loses the hand
/// at once, whatever was chosen.
/// </summary>
public sealed class RpsHand
{
    private readonly Dictionary<int, RpsChoice> _choices = [];
    private readonly int _second;

    /// <param name="bet">What each seat put in; the winner is credited both.</param>
    public RpsHand(int firstSeat, int secondSeat, long bet)
    {
        if (firstSeat == secondSeat)
        {
            throw new ArgumentException("A hand needs two different seats", nameof(secondSeat));
        }

        if (bet <= 0)
        {
            throw new ArgumentException("The bet must be positive", nameof(bet));
        }

        FirstSeat = firstSeat;
        _second = secondSeat;
        Bet = bet;
    }

    public int FirstSeat { get; }

    public long Bet { get; }

    /// <summary>The seat that gave up the hand, when one did.</summary>
    public int? ForfeitedSeat { get; private set; }

    public bool IsComplete => ForfeitedSeat is not null || _choices.Count == 2;

    /// <summary>The seat that must choose; <c>null</c> once the hand is over.</summary>
    public int? CurrentSeat => IsComplete ? null : _choices.ContainsKey(FirstSeat) ? _second : FirstSeat;

    /// <summary>Both seats have chosen, so the choices are no secret any more.</summary>
    public bool Revealed => _choices.Count == 2;

    public bool HasChosen(int seat) => _choices.ContainsKey(seat);

    /// <summary>What the seat chose, whether or not it may be shown yet (see <see cref="Revealed"/>).</summary>
    public RpsChoice? ChoiceOf(int seat) => _choices.TryGetValue(seat, out var choice) ? choice : null;

    /// <summary>Plays a choice for the seat whose turn it is.</summary>
    /// <returns><c>false</c> when the hand is over or it is not that seat's turn; nothing changes then.</returns>
    public bool Choose(int seat, RpsChoice choice)
    {
        if (CurrentSeat != seat)
        {
            return false;
        }

        _choices[seat] = choice;
        return true;
    }

    /// <returns><c>false</c> when the hand is over or the seat is not in it; nothing changes then.</returns>
    public bool Forfeit(int seat)
    {
        if (IsComplete || (seat != FirstSeat && seat != _second))
        {
            return false;
        }

        ForfeitedSeat = seat;
        return true;
    }

    /// <summary>How the hand ended for a seat; <c>null</c> while it runs or for a seat that is not in it.</summary>
    public RpsOutcome? OutcomeOf(int seat)
    {
        if (!IsComplete || (seat != FirstSeat && seat != _second))
        {
            return null;
        }

        if (ForfeitedSeat is { } forfeited)
        {
            return forfeited == seat ? RpsOutcome.Loss : RpsOutcome.Win;
        }

        var (mine, theirs) = (_choices[seat], _choices[seat == FirstSeat ? _second : FirstSeat]);
        return mine == theirs ? RpsOutcome.Tie : Beats(mine, theirs) ? RpsOutcome.Win : RpsOutcome.Loss;
    }

    /// <summary>What each seat is credited back: both bets to the winner, each its bet on a tie. <c>null</c> while the hand runs.</summary>
    public IReadOnlyDictionary<int, long>? Winnings => IsComplete
        ? new[] { FirstSeat, _second }.ToDictionary(seat => seat, seat => OutcomeOf(seat) switch
        {
            RpsOutcome.Win => 2 * Bet,
            RpsOutcome.Tie => Bet,
            _ => 0L,
        })
        : null;

    public static bool Beats(RpsChoice choice, RpsChoice other) =>
        (choice, other) is (RpsChoice.Rock, RpsChoice.Scissors) or (RpsChoice.Paper, RpsChoice.Rock) or (RpsChoice.Scissors, RpsChoice.Paper);
}
