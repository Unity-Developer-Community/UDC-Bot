using CasinoWeb.Data;
using CasinoWeb.Games.Poker;
using CasinoWeb.Tables;
using CasinoWeb.Tests.Poker;
using Microsoft.AspNetCore.DataProtection;

namespace CasinoWeb.Tests.Tables;

/// <summary>
/// The journal of <see cref="PokerTableGame"/> is what a restore replays: the same deck and the same accepted calls must give
/// back the same hand at every street and at the showdown.
/// </summary>
public sealed class PokerTableGameJournalTests
{
    private readonly FakeWebCasinoStore _store = new(new FakeCasinoRepo());
    private readonly GameSaves _saves;
    private readonly PokerTableGame _game = new(new TableStakes(5, 10), () => HoldemTestKit.Deck(0, 3, null, "2h 7s 9h Js 3d"));

    public PokerTableGameJournalTests() => _saves = new GameSaves(_store, new EphemeralDataProtectionProvider());

    private PokerHandRecord Record => Assert.IsType<PokerGameSnapshot>(_game.Snapshot()).Hand!;

    /// <summary>The game's snapshot as it comes back from the protected bytes in the store.</summary>
    private async Task<PokerHandRecord> StoredRecordAsync()
    {
        await _saves.SaveAsync("poker:1", _game.Snapshot(), DateTimeOffset.UtcNow);
        return Assert.IsType<PokerGameSnapshot>(_saves.Read<GameSnapshot>(_store.Games["poker:1"].State)).Hand!;
    }

    private static string Describe(PokerHandView view) => string.Join(
        ';',
        $"{view.Street} board={string.Join(' ', view.Board)} pot={view.Pot} bet={view.CurrentBet} button={view.ButtonSeat}",
        $"seats={string.Join(',', view.Seats.Select(s => $"{s.Seat}:{s.Committed}/{s.RoundBet}/{s.Folded}/{s.AllIn}"))}",
        $"pots={string.Join(',', view.Pots.Select(p => $"{p.Amount}[{string.Join(' ', p.EligibleSeats)}]"))}",
        $"options={(view.Options is { } o ? $"{o.Seat}:{string.Join(' ', o.Kinds)}/{o.CallAmount}/{o.MinRaiseTo}/{o.MaxRaiseTo}/{o.AllInTo}" : "-")}",
        $"result={(view.Result is { } r ? $"{r.Showdown}:{string.Join(',', r.Winnings.OrderBy(w => w.Key).Select(w => $"{w.Key}={w.Value}"))}:{string.Join(',', r.Pots.Select(p => $"{p.Amount}[{string.Join(' ', p.WinnerSeats)}]"))}:{string.Join(',', r.Shown.Select(h => $"{h.Seat}={h.Description}"))}" : "-")}");

    private static string Describe(HoldemHand hand) => Describe(new PokerHandView(
        hand.Street,
        [.. hand.Board],
        hand.TotalPot,
        hand.Pots,
        hand.Button,
        hand.SmallBlindSeat,
        hand.BigBlindSeat,
        hand.CurrentBet,
        [.. hand.Players.Select(p => new PokerSeatView(p.Seat, p.Committed, p.RoundCommitted, p.Folded, p.IsAllIn, null))],
        hand.Options,
        hand.Result));

    /// <summary>The hand as the table's game shows it, for the seat to act so its options are in.</summary>
    private string Live() => Describe((PokerHandView)_game.View(_game.SeatToAct)!);

    private void AssertReplayMatches() => Assert.Equal(Live(), Describe(Record.Replay()));

    [Fact]
    public async Task Replaying_the_journal_gives_the_same_hand_at_each_street_and_at_showdown()
    {
        _game.Deal([new DealtSeat(0, 1000), new DealtSeat(1, 1000), new DealtSeat(2, 200)]);
        AssertReplayMatches();

        // The setup is what was dealt, and nothing is journaled yet.
        Assert.Equal((0, 5L, 10L), (Record.Button, Record.SmallBlind, Record.BigBlind));
        Assert.Empty(Record.Moves);

        var script = new (string Step, Func<bool> Play)[]
        {
            ("preflop: seat 0 calls", () => _game.Act(0, new TableAction("call"))),
            ("seat 1 calls", () => _game.Act(1, new TableAction("call"))),
            ("seat 2 checks, flop", () => _game.Act(2, new TableAction("check"))),
            ("seat 1 bets 20", () => _game.Act(1, new TableAction("bet", 20))),
            ("seat 2 raises to 60", () => _game.Act(2, new TableAction("raise", 60))),
            ("seat 0 folds", () => _game.Act(0, new TableAction("fold"))),
            ("seat 1 calls, turn", () => _game.Act(1, new TableAction("call"))),
            ("seat 2's balance only covers 30 more", () => { _game.LimitStake(2, 30); return true; }),
            ("seat 1 checks", () => _game.Act(1, new TableAction("check"))),
            ("seat 2 checks, river", () => _game.Act(2, new TableAction("check"))),
            ("seat 1 checks", () => _game.Act(1, new TableAction("check"))),
            ("seat 2 checks, showdown", () => _game.Act(2, new TableAction("check"))),
        };
        var streets = new HashSet<HoldemStreet>();
        foreach (var (step, play) in script)
        {
            Assert.True(play(), step);
            if (_game.View(null) is PokerHandView view)
                streets.Add(view.Street);

            // After a showdown nobody is left to act, so the view has no turn seat to ask options for.
            Assert.Equal(Describe((PokerHandView)_game.View(_game.SeatToAct)!), Describe(Record.Replay()));

            // Through the protected JSON the store keeps: the same deck, seats and moves, and a replay that gives the same hand.
            var stored = await StoredRecordAsync();
            Assert.Equal(Record.Deck, stored.Deck);
            Assert.Equal(Record.Seats, stored.Seats);
            Assert.Equal(Record.Moves, stored.Moves);
            Assert.Equal((Record.Button, Record.SmallBlind, Record.BigBlind), (stored.Button, stored.SmallBlind, stored.BigBlind));
            Assert.Equal(Live(), Describe(stored.Replay()));
            var live = Record.Replay();
            var restored = stored.Replay();
            Assert.Equal(live.Players.Select(p => (p.Seat, p.Stake, p.Committed, p.RoundCommitted, p.Folded, string.Join(' ', p.HoleCards))),
                restored.Players.Select(p => (p.Seat, p.Stake, p.Committed, p.RoundCommitted, p.Folded, string.Join(' ', p.HoleCards))));
        }

        Assert.False(_game.IsRunning);
        Assert.Equal([HoldemStreet.Preflop, HoldemStreet.Flop, HoldemStreet.Turn, HoldemStreet.River, HoldemStreet.Showdown], streets.Order());
        Assert.True(Record.Replay().Result!.Showdown);
    }

    [Fact]
    public void A_hand_won_by_a_forfeit_replays_to_the_same_result()
    {
        _game.Deal([new DealtSeat(0, 1000), new DealtSeat(1, 1000), new DealtSeat(2, 1000)]);
        Assert.True(_game.Forfeit(1));
        Assert.True(_game.Forfeit(2));

        Assert.False(_game.IsRunning);
        Assert.Equal(Live(), Describe(Record.Replay()));
        Assert.False(Record.Replay().Result!.Showdown);
    }

    [Fact]
    public void Refused_calls_are_not_journaled()
    {
        _game.Deal([new DealtSeat(0, 1000), new DealtSeat(1, 1000), new DealtSeat(2, 1000)]);

        Assert.False(_game.Act(1, new TableAction("call")));
        Assert.False(_game.Act(0, new TableAction("check")));
        Assert.False(_game.Act(0, new TableAction("juggle")));
        Assert.False(_game.Act(0, new TableAction("raise", 11)));
        Assert.True(_game.Forfeit(0));
        Assert.False(_game.Forfeit(0));
        _game.LimitStake(1, 100_000);
        _game.LimitStake(7, 0);

        Assert.Equal([new PokerMove(PokerMoveKind.Forfeit, 0)], Record.Moves);
    }

    [Fact]
    public void A_cancelled_deal_leaves_no_hand_and_the_next_one_starts_a_new_journal()
    {
        _game.Deal([new DealtSeat(0, 1000), new DealtSeat(1, 1000)]);
        Assert.True(_game.Forfeit(1));

        _game.Cancel();
        Assert.Equal(new PokerGameSnapshot(-1, -1, null), _game.Snapshot());

        _game.Deal([new DealtSeat(0, 1000), new DealtSeat(1, 1000)]);
        Assert.Empty(Record.Moves);
    }
}
