using System.Text.Json.Serialization;
using CasinoWeb.Games.Poker;
using CasinoWeb.Games.Rps;
using DiscordBot.Domain;

namespace CasinoWeb.Tables;

/// <summary>
/// A whole table as it is saved: enough to put it back as it was. Clocks and connections are not part of it (a seat comes back
/// away, and every deadline starts again at the restore).
/// </summary>
/// <param name="Hand">The hand being played, or the last one while it waits to be paid or replaced; <c>null</c> before the first deal.</param>
/// <param name="Game">The rules' own state: the button and the running hand's setup and journal.</param>
/// <param name="Kind">The game played; a save written before there were several games has none and is a poker table.</param>
public sealed record TableSnapshot(
    int Id,
    TableStakes Stakes,
    IReadOnlyList<SeatSnapshot> Seats,
    int HandNumber,
    int AiCount,
    HandSnapshot? Hand,
    GameSnapshot Game,
    TableGameKind Kind = TableGameKind.Poker);

public sealed record SeatSnapshot(int Number, ulong? UserId, string Name, int MissedTurns, bool StandUpAfterHand)
{
    public bool IsAi => UserId is null;
}

/// <param name="Participants">Everyone dealt into the hand, those who left it included: their tokens are still in the pot.</param>
/// <param name="Finished">The rules ended the hand.</param>
/// <param name="Settled">The players were paid (or the hand was given back); it stays in the snapshot until the next deal.</param>
public sealed record HandSnapshot(int Number, IReadOnlyList<ParticipantSnapshot> Participants, bool Finished, bool Settled);

/// <param name="Reserved">The tokens taken from the player's balance for this hand.</param>
public sealed record ParticipantSnapshot(int Seat, ulong? UserId, long Reserved);

/// <summary>What the game of a table adds to its snapshot; the shape depends on the game.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "Type")]
[JsonDerivedType(typeof(PokerGameSnapshot), "poker")]
[JsonDerivedType(typeof(BlackjackGameSnapshot), "blackjack")]
[JsonDerivedType(typeof(RpsGameSnapshot), "rps")]
public abstract record GameSnapshot;

/// <param name="Button">The seat that had the button in the last deal; -1 before the first.</param>
/// <param name="PreviousButton">The button before it, which a cancelled deal goes back to.</param>
/// <param name="Hand">The setup and journal of the hand the table holds; <c>null</c> before the first deal.</param>
public sealed record PokerGameSnapshot(int Button, int PreviousButton, PokerHandRecord? Hand) : GameSnapshot;

public enum PokerMoveKind
{
    Act,
    Forfeit,
    CapStake,
}

/// <summary>One call the rules accepted. <see cref="Amount"/> is the bet of an <see cref="PokerMoveKind.Act"/> or the new stake of a <see cref="PokerMoveKind.CapStake"/>.</summary>
public sealed record PokerMove(PokerMoveKind Kind, int Seat, HoldemActionKind Action = HoldemActionKind.Fold, long Amount = 0);

/// <summary>
/// How a hand was dealt and every accepted call since. <see cref="HoldemHand"/> is pure, so the same deck and the same calls
/// in the same order give back the same hand at every street.
/// </summary>
/// <param name="Deck">The whole deck in the order it was dealt from.</param>
public sealed record PokerHandRecord(
    IReadOnlyList<HoldemSeat> Seats,
    int Button,
    long SmallBlind,
    long BigBlind,
    IReadOnlyList<Card> Deck,
    IReadOnlyList<PokerMove> Moves)
{
    /// <summary>Deals the hand again and plays the journal into it. Throws when the rules refuse a move that was accepted when it was made.</summary>
    public HoldemHand Replay()
    {
        var hand = new HoldemHand(Seats, Button, SmallBlind, BigBlind, Deck);
        foreach (var move in Moves)
        {
            var accepted = move.Kind switch
            {
                PokerMoveKind.Act => hand.Act(move.Seat, move.Action, move.Amount).Accepted,
                PokerMoveKind.Forfeit => hand.Forfeit(move.Seat),
                PokerMoveKind.CapStake => Cap(hand, move),
                _ => false,
            };
            if (!accepted)
            {
                throw new InvalidOperationException($"The saved hand cannot be replayed: {move.Kind} of seat {move.Seat} is refused");
            }
        }

        return hand;
    }

    private static bool Cap(HoldemHand hand, PokerMove move)
    {
        var player = hand.PlayerAt(move.Seat);
        if (player is null || hand.IsComplete || move.Amount < player.Committed || move.Amount >= player.Stake)
        {
            return false;
        }

        hand.CapStake(move.Seat, move.Amount);
        return true;
    }
}

/// <param name="Hand">The setup and journal of the hand the table holds; <c>null</c> before the first deal.</param>
public sealed record BlackjackGameSnapshot(BlackjackHandRecord? Hand) : GameSnapshot;

public enum BlackjackMoveKind
{
    Act,
    Forfeit,
}

/// <summary>One call the rules accepted: an action of the seat, or the seat leaving (it stands from then on).</summary>
public sealed record BlackjackMove(BlackjackMoveKind Kind, int Seat, BlackjackPlayerAction Action = BlackjackPlayerAction.Stand);

/// <summary>
/// How a blackjack hand was dealt and every accepted call since. The bot's <see cref="Blackjack"/> deals from a given deck order
/// and the dealer's play follows from the cards, so the same deck and the same calls in the same order give back the same hand.
/// </summary>
/// <param name="Seats">The seats dealt in, in seat order.</param>
/// <param name="Bet">What each seat bet at the deal; a double down in <paramref name="Moves"/> doubles it again on replay.</param>
/// <param name="Deck">The whole deck in the order it was dealt from, the cards already dealt included.</param>
public sealed record BlackjackHandRecord(IReadOnlyList<int> Seats, long Bet, IReadOnlyList<Card> Deck, IReadOnlyList<BlackjackMove> Moves);

/// <param name="First">The seat that chose first in the last deal; -1 before the first. The next hand starts with the other seat.</param>
/// <param name="PreviousFirst">The first chooser before it, which a cancelled deal goes back to.</param>
/// <param name="Hand">The setup and journal of the hand the table holds; <c>null</c> before the first deal.</param>
public sealed record RpsGameSnapshot(int First, int PreviousFirst, RpsHandRecord? Hand) : GameSnapshot;

public enum RpsMoveKind
{
    Choose,
    Forfeit,
}

/// <summary>One call the rules accepted: a choice of the seat, or the seat giving up the hand (it left or its turn ran out).</summary>
public sealed record RpsMove(RpsMoveKind Kind, int Seat, RpsChoice Choice = RpsChoice.Rock);

/// <summary>How a Rock Paper Scissors hand was dealt and every accepted call since: the hand is pure, so the same first chooser and the same calls give back the same hand.</summary>
/// <param name="Seats">The two seats dealt in, in seat order.</param>
/// <param name="Bet">What each seat put in at the deal.</param>
/// <param name="First">The seat that chooses first.</param>
public sealed record RpsHandRecord(IReadOnlyList<int> Seats, long Bet, int First, IReadOnlyList<RpsMove> Moves);
