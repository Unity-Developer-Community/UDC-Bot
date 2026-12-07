using System.Security.Cryptography;
using CasinoWeb.Games.Rps;

namespace CasinoWeb.Tables;

/// <summary>
/// Rock Paper Scissors at one table of two seats: <see cref="RpsHand"/> plus the first chooser, who alternates between hands.
/// The bet of a hand is the table's one stake, taken from both players at the deal; the winner is credited both bets, a tie gives
/// each its bet back, and a seat that leaves or lets its turn run out loses the hand. The seats choose one after the other, and
/// no view carries a choice before both have chosen.
/// </summary>
public sealed class RpsTableGame(TableStakes stakes, Func<RpsChoice>? aiChoice = null) : ITableGame
{
    public const int Seats = 2;

    /// <summary>The action the table plays for a player whose turn ran out; no client can send it (see <see cref="Price"/>).</summary>
    public const string TimeoutWord = "timeout";

    private readonly Func<RpsChoice> _aiChoice = aiChoice ?? RandomChoice;
    private RpsHand? _hand;
    private RpsHandRecord? _record;
    private readonly List<RpsMove> _journal = [];
    private int _first = -1;
    private int _previousFirst = -1;

    public string Name => "Rock Paper Scissors";

    public TableGameKind Kind => TableGameKind.RockPaperScissors;

    public int MaxSeats => Seats;

    public int MinPlayers => 2;

    public long MinBalance => MinBalanceFor(stakes);

    public long MaxStake => MaxStakeFor(stakes);

    /// <summary>A player needs one bet to sit and to be dealt into a hand.</summary>
    public static long MinBalanceFor(TableStakes stakes) => stakes.BigBlind;

    /// <summary>The bet, which is all a player puts in.</summary>
    public static long MaxStakeFor(TableStakes stakes) => stakes.BigBlind;

    public bool IsRunning => _hand is { IsComplete: false };

    public int? SeatToAct => IsRunning ? _hand!.CurrentSeat : null;

    public IReadOnlyDictionary<int, long>? Winnings => _hand?.Winnings;

    public IReadOnlyDictionary<int, long> Deal(IReadOnlyList<DealtSeat> seats)
    {
        if (seats.Count != Seats)
        {
            throw new ArgumentException($"A hand of Rock Paper Scissors has {Seats} players", nameof(seats));
        }

        var ordered = seats.Select(s => s.Seat).OrderBy(s => s).ToList();
        // The first chooser alternates: the seat that did not choose first last time, or the lower seat for a new pair.
        var first = ordered.Contains(_first) ? ordered.First(s => s != _first) : ordered[0];
        _hand = new RpsHand(first, ordered.First(s => s != first), stakes.BigBlind);
        _record = new RpsHandRecord(ordered, stakes.BigBlind, first, []);
        _journal.Clear();
        _previousFirst = _first;
        _first = first;
        return ordered.ToDictionary(s => s, _ => stakes.BigBlind);
    }

    public void Cancel()
    {
        _hand = null;
        _record = null;
        _journal.Clear();
        _first = _previousFirst;
    }

    public GameSnapshot Snapshot() =>
        new RpsGameSnapshot(_first, _previousFirst, _record is null ? null : _record with { Moves = [.. _journal] });

    public void Restore(GameSnapshot snapshot)
    {
        if (snapshot is not RpsGameSnapshot saved)
        {
            throw new InvalidOperationException($"A Rock Paper Scissors table cannot restore a {snapshot.GetType().Name}");
        }

        // The hand is replayed before anything is set, so a snapshot that cannot be replayed leaves the game untouched.
        var hand = saved.Hand is { } record ? Replay(record, saved.First) : null;
        _hand = hand;
        _record = saved.Hand;
        _journal.Clear();
        _journal.AddRange(saved.Hand?.Moves ?? []);
        _first = saved.First;
        _previousFirst = saved.PreviousFirst;
    }

    private RpsHand Replay(RpsHandRecord record, int first)
    {
        if (record.Bet != stakes.BigBlind
            || record.Seats.Count != Seats
            || record.Seats.Any(s => s < 0 || s >= Seats)
            || record.Seats.Distinct().Count() != Seats
            || !record.Seats.Contains(record.First)
            || record.First != first)
        {
            throw new InvalidOperationException("The saved Rock Paper Scissors hand does not fit the table");
        }

        var hand = new RpsHand(record.First, record.Seats.First(s => s != record.First), record.Bet);
        foreach (var move in record.Moves)
        {
            var accepted = move.Kind switch
            {
                RpsMoveKind.Choose => hand.Choose(move.Seat, move.Choice),
                RpsMoveKind.Forfeit => hand.Forfeit(move.Seat),
                _ => false,
            };
            if (!accepted)
            {
                throw new InvalidOperationException($"The saved Rock Paper Scissors hand cannot be replayed: {move.Kind} of seat {move.Seat} is refused");
            }
        }

        return hand;
    }

    public ActionQuote Price(int seat, TableAction action)
    {
        if (_hand is not { IsComplete: false } hand)
        {
            return new ActionQuote(TableRefusal.HandOver, 0);
        }

        if (hand.CurrentSeat != seat)
        {
            return new ActionQuote(TableRefusal.NotYourTurn, 0);
        }

        return Parse(action.Kind) is null
            ? new ActionQuote(TableRefusal.NotAllowed, 0)
            : new ActionQuote(TableRefusal.None, 0);
    }

    public bool Act(int seat, TableAction action)
    {
        if (_hand is null)
        {
            return false;
        }

        if (action.Kind == TimeoutWord)
        {
            return Forfeit(seat);
        }

        if (Parse(action.Kind) is not { } choice || !_hand.Choose(seat, choice))
        {
            return false;
        }

        _journal.Add(new RpsMove(RpsMoveKind.Choose, seat, choice));
        return true;
    }

    public TableAction TimeoutAction(int seat) => new(TimeoutWord);

    public TableAction AiAction(int seat) => new(Word(_aiChoice()));

    public bool Forfeit(int seat)
    {
        if (!(_hand?.Forfeit(seat) ?? false))
        {
            return false;
        }

        _journal.Add(new RpsMove(RpsMoveKind.Forfeit, seat));
        return true;
    }

    /// <summary>The bet is taken at the deal, so a changed balance needs nothing here.</summary>
    public void LimitStake(int seat, long tokensLeft)
    {
    }

    public HandView? View(int? viewerSeat)
    {
        if (_hand is not { } hand)
        {
            return null;
        }

        var winnings = hand.Winnings;
        var seats = _record!.Seats.Select(seat => new RpsSeatView(
            seat,
            hand.Bet,
            hand.HasChosen(seat),
            // A choice leaves the server only once both seats have chosen, to every viewer, the chooser included.
            hand.Revealed ? hand.ChoiceOf(seat) : null,
            hand.OutcomeOf(seat),
            hand.ForfeitedSeat == seat,
            winnings?.GetValueOrDefault(seat) ?? 0)).ToList();
        IReadOnlyList<RpsChoice>? options = hand.CurrentSeat is { } current && viewerSeat == current ? Enum.GetValues<RpsChoice>() : null;
        return new RpsTableHandView(seats, hand.FirstSeat, hand.IsComplete, options);
    }

    /// <summary>The wire word of a choice, as the hub reads it.</summary>
    public static string Word(RpsChoice choice) => char.ToLowerInvariant(choice.ToString()[0]) + choice.ToString()[1..];

    private static RpsChoice RandomChoice() => (RpsChoice)RandomNumberGenerator.GetInt32(Enum.GetValues<RpsChoice>().Length);

    private static RpsChoice? Parse(string text)
    {
        foreach (var choice in Enum.GetValues<RpsChoice>())
        {
            if (string.Equals(choice.ToString(), text, StringComparison.OrdinalIgnoreCase))
            {
                return choice;
            }
        }

        return null;
    }
}
