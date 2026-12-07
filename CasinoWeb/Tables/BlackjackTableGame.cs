using System.Security.Cryptography;
using DiscordBot.Domain;

namespace CasinoWeb.Tables;

/// <summary>
/// Blackjack at one table: the bot's <see cref="Blackjack"/> with several players against the dealer, unchanged (one action per
/// player per round in seat order, the dealer hits soft 17, a natural pays 1:1 and beats a dealer natural). The bet of a hand is
/// the table's one stake, taken at the deal; only a double down takes a second one. The dealer plays in the same call that ends
/// the last player's turn, so the hole card is never part of a view while the hand runs.
/// </summary>
public sealed class BlackjackTableGame(TableStakes stakes, Func<int, IReadOnlyList<Card>>? shuffle = null) : ITableGame
{
    public const int Seats = 6;

    private readonly Func<int, IReadOnlyList<Card>> _shuffle = shuffle ?? ShuffledDeck;
    private Round? _round;
    private BlackjackHandRecord? _record;
    private readonly List<BlackjackMove> _journal = [];

    public string Name => "Blackjack";

    public TableGameKind Kind => TableGameKind.Blackjack;

    public int MaxSeats => Seats;

    public int MinPlayers => 1;

    public bool NeedsHuman => true;

    public long MinBalance => MinBalanceFor(stakes);

    public long MaxStake => MaxStakeFor(stakes);

    /// <summary>A player needs one bet to sit and to be dealt into a hand.</summary>
    public static long MinBalanceFor(TableStakes stakes) => stakes.BigBlind;

    /// <summary>The bet and the second bet of a double down.</summary>
    public static long MaxStakeFor(TableStakes stakes) => stakes.BigBlind * 2;

    public bool IsRunning => _round is { Finished: false };

    public int? SeatToAct => IsRunning ? _round!.SeatToAct : null;

    public IReadOnlyDictionary<int, long>? Winnings => _round is { Finished: true } round ? round.Winnings : null;

    /// <summary>One standard deck per player, shuffled with a cryptographic generator, top card first, as the Discord game builds it.</summary>
    public static IReadOnlyList<Card> ShuffledDeck(int players)
    {
        var cards = new List<Card>(52 * players);
        for (var copy = 0; copy < players; copy++)
        {
            foreach (var suit in new[] { CardSuit.Hearts, CardSuit.Diamonds, CardSuit.Clubs, CardSuit.Spades })
            {
                for (var value = 1; value <= 13; value++)
                {
                    cards.Add(new Card(value, suit));
                }
            }
        }

        for (var i = cards.Count - 1; i > 0; i--)
        {
            var k = RandomNumberGenerator.GetInt32(i + 1);
            (cards[i], cards[k]) = (cards[k], cards[i]);
        }

        return cards;
    }

    public IReadOnlyDictionary<int, long> Deal(IReadOnlyList<DealtSeat> seats)
    {
        var order = seats.Select(s => s.Seat).OrderBy(s => s).ToList();
        var record = new BlackjackHandRecord(order, stakes.BigBlind, [.. _shuffle(order.Count)], []);
        _round = Round.Start(record);
        _record = record;
        _journal.Clear();
        return order.ToDictionary(s => s, _ => stakes.BigBlind);
    }

    public void Cancel()
    {
        _round = null;
        _record = null;
        _journal.Clear();
    }

    public GameSnapshot Snapshot() => new BlackjackGameSnapshot(_record is null ? null : _record with { Moves = [.. _journal] });

    public void Restore(GameSnapshot snapshot)
    {
        if (snapshot is not BlackjackGameSnapshot saved)
        {
            throw new InvalidOperationException($"A blackjack table cannot restore a {snapshot.GetType().Name}");
        }

        // The hand is replayed before anything is set, so a snapshot that cannot be replayed leaves the game untouched.
        var round = saved.Hand is { } record ? Replay(record) : null;
        _round = round;
        _record = saved.Hand;
        _journal.Clear();
        _journal.AddRange(saved.Hand?.Moves ?? []);
    }

    private Round Replay(BlackjackHandRecord record)
    {
        if (record.Bet != stakes.BigBlind
            || record.Seats.Count is < 1 or > Seats
            || record.Seats.Any(s => s < 0 || s >= Seats)
            || record.Seats.Distinct().Count() != record.Seats.Count
            || record.Deck.Count < 2 * (record.Seats.Count + 1))
        {
            throw new InvalidOperationException("The saved blackjack hand does not fit the table");
        }

        var round = Round.Start(record);
        foreach (var move in record.Moves)
        {
            var accepted = move.Kind switch
            {
                BlackjackMoveKind.Act => round.Act(move.Seat, move.Action),
                BlackjackMoveKind.Forfeit => round.Forfeit(move.Seat),
                _ => false,
            };
            if (!accepted)
            {
                throw new InvalidOperationException($"The saved blackjack hand cannot be replayed: {move.Kind} of seat {move.Seat} is refused");
            }
        }

        return round;
    }

    public ActionQuote Price(int seat, TableAction action)
    {
        if (_round is not { Finished: false } round)
        {
            return new ActionQuote(TableRefusal.HandOver, 0);
        }

        if (round.SeatToAct != seat)
        {
            return new ActionQuote(TableRefusal.NotYourTurn, 0);
        }

        return Parse(action.Kind) switch
        {
            BlackjackPlayerAction.Hit or BlackjackPlayerAction.Stand => new ActionQuote(TableRefusal.None, 0),
            BlackjackPlayerAction.DoubleDown => new ActionQuote(TableRefusal.None, round.BetOf(seat)),
            _ => new ActionQuote(TableRefusal.NotAllowed, 0),
        };
    }

    public bool Act(int seat, TableAction action)
    {
        if (_round is null || Parse(action.Kind) is not { } kind || !_round.Act(seat, kind))
        {
            return false;
        }

        _journal.Add(new BlackjackMove(BlackjackMoveKind.Act, seat, kind));
        return true;
    }

    public TableAction TimeoutAction(int seat) => new(ActionWord(BlackjackPlayerAction.Stand));

    public TableAction AiAction(int seat) =>
        new(ActionWord(_round!.ValueOf(seat) < 17 ? BlackjackPlayerAction.Hit : BlackjackPlayerAction.Stand));

    public bool Forfeit(int seat)
    {
        if (_round is null || !_round.Forfeit(seat))
        {
            return false;
        }

        _journal.Add(new BlackjackMove(BlackjackMoveKind.Forfeit, seat));
        return true;
    }

    /// <summary>The bet is taken at the deal and a double down is priced when it is asked, so a changed balance needs nothing here.</summary>
    public void LimitStake(int seat, long tokensLeft)
    {
    }

    public HandView? View(int? viewerSeat) => _round?.View(viewerSeat);

    /// <summary>The wire word of an action, as the hub reads it.</summary>
    public static string ActionWord(BlackjackPlayerAction action) => char.ToLowerInvariant(action.ToString()[0]) + action.ToString()[1..];

    private static BlackjackPlayerAction? Parse(string text)
    {
        foreach (var action in Enum.GetValues<BlackjackPlayerAction>())
        {
            if (string.Equals(action.ToString(), text, StringComparison.OrdinalIgnoreCase))
            {
                return action;
            }
        }

        return null;
    }

    /// <summary>One hand: the bot's game with a player per seat, and what the table adds around it.</summary>
    private sealed class Round
    {
        private readonly Blackjack _game;
        private readonly Dictionary<int, DiscordGamePlayer> _players = [];
        private readonly HashSet<int> _forfeited = [];

        // The game deals from the saved deck order instead of a shuffled one, so a hand can be replayed.
        private Round(IEnumerable<Card> deck) => _game = new Blackjack(deck);

        public bool Finished => _game.IsCompleted;

        public IReadOnlyDictionary<int, long>? Winnings { get; private set; }

        public int? SeatToAct => _game.CurrentPlayer is DiscordGamePlayer player ? SeatOf(player) : null;

        /// <summary>Deals the hand; one that needs no action (naturals all round) is already finished.</summary>
        public static Round Start(BlackjackHandRecord record)
        {
            var round = new Round(record.Deck);
            foreach (var seat in record.Seats)
            {
                // The user id only has to tell the seats apart: nothing here looks at it.
                round._players[seat] = new DiscordGamePlayer { UserId = (ulong)seat + 1, Bet = record.Bet, IsReady = true };
            }

            round._game.StartGame(record.Seats.Select(s => (GamePlayer)round._players[s]));
            round.Advance();
            return round;
        }

        public long BetOf(int seat) => _players[seat].Bet;

        public int ValueOf(int seat) => _game.GetPlayerValue(_players[seat]);

        public bool Act(int seat, BlackjackPlayerAction action)
        {
            if (_game.IsCompleted || !_players.TryGetValue(seat, out var player) || !_game.CanPlayerAct(player))
            {
                return false;
            }

            var played = _game.GameData[player].Actions.Count;
            _game.DoPlayerAction(player, action);
            // A hit on an empty deck draws nothing and records nothing: the call is refused.
            if (_game.GameData[player].Actions.Count == played)
            {
                return false;
            }

            Advance();
            return true;
        }

        /// <summary>A player who left stands, now or when their turn comes.</summary>
        public bool Forfeit(int seat)
        {
            if (_game.IsCompleted || !_players.ContainsKey(seat) || !_forfeited.Add(seat))
            {
                return false;
            }

            Advance();
            return true;
        }

        public HandView View(int? viewerSeat)
        {
            var running = !_game.IsCompleted;
            var seats = _players.OrderBy(p => p.Key).Select(p => SeatView(p.Key, p.Value)).ToList();
            // The dealer's second card stays face down until the dealer plays, which ends the hand.
            var dealer = running ? _game.DealerCards.Take(1).ToList() : [.. _game.DealerCards];
            List<BlackjackPlayerAction>? options = running && viewerSeat is { } seat && SeatToAct == seat
                ? [BlackjackPlayerAction.Hit, BlackjackPlayerAction.Stand, BlackjackPlayerAction.DoubleDown]
                : null;
            return new BlackjackTableHandView(seats, dealer, BlackjackHelper.CalculateHandValue(dealer), !running, options);
        }

        private BlackjackSeatView SeatView(int seat, DiscordGamePlayer player)
        {
            var cards = _game.GameData[player].PlayerCards.ToList();
            var finished = _game.IsCompleted;
            return new BlackjackSeatView(
                seat,
                player.Bet,
                cards,
                BlackjackHelper.CalculateHandValue(cards),
                BlackjackHelper.IsBusted(cards),
                BlackjackHelper.IsBlackjack(cards),
                _forfeited.Contains(seat) || IsDone(player),
                finished ? player.Result : GamePlayerResult.NoResult,
                finished ? Winnings!.GetValueOrDefault(seat) : 0);
        }

        private bool IsDone(DiscordGamePlayer player)
        {
            var last = _game.GameData[player].Actions.LastOrDefault();
            return last is BlackjackPlayerAction.Stand or BlackjackPlayerAction.DoubleDown;
        }

        private int SeatOf(DiscordGamePlayer player) => _players.First(p => p.Value == player).Key;

        /// <summary>Stands the players who left as their turn comes; once nobody is left to act, the dealer plays and the hand is paid.</summary>
        private void Advance()
        {
            while (_game.CurrentPlayer is DiscordGamePlayer current && _forfeited.Contains(SeatOf(current)))
            {
                _game.DoPlayerAction(current, BlackjackPlayerAction.Stand);
            }

            if (_game.CurrentPlayer is not null)
            {
                return;
            }

            // The dealer's actions complete at once; the awaits only follow the game's async signature. A dealer who cannot draw
            // (a saved deck that ran out) would hit forever, so the loop stops when an action adds nothing.
            while (_game.HasNextDealerAction())
            {
                var before = _game.DealerActions.Count;
                _game.DoNextDealerAction().GetAwaiter().GetResult();
                if (_game.DealerActions.Count == before)
                {
                    break;
                }
            }

            var results = _game.EndGame();
            // The bet is back with a win (twice the bet), a tie (the bet) and not with a loss; a doubled bet counts doubled.
            Winnings = results.ToDictionary(r => SeatOf((DiscordGamePlayer)r.player), r => r.player.Bet + r.payout);
        }
    }
}
