using CasinoWeb.Data;
using CasinoWeb.Tables;
using DiscordBot.Services.Fun.Casino;
using DiscordBot.Settings;
using Microsoft.AspNetCore.DataProtection;

namespace CasinoWeb.Tests.Tables;

/// <summary>
/// What a table takes from its game: how many players a hand needs, and the kind its bets and log lines are named after. The
/// game here is a stand-in that deals each seat a bet of 10 and never ends the hand by itself.
/// </summary>
public sealed class TableMinPlayersTests
{
    private const ulong Ann = 1;
    private const ulong Bob = 2;

    private readonly FakeCasinoDatabase _database = new();
    private readonly RecordingLoggingService _logging = new();
    private readonly FakeTimeProvider _clock = new(DateTimeOffset.UtcNow);
    private readonly BotSettings _settings = new() { Casino = new CasinoSettings { Enabled = true, StartingTokens = 1000 } };
    private readonly FakeWebCasinoStore _store;

    public TableMinPlayersTests() => _store = new FakeWebCasinoStore(_database.Repo);

    private Table NewTable(int minPlayers) => new(
        1, new TableStakes(0, 10), new BetEachGame(minPlayers), new TableLedger(new CasinoService(_database, _logging, _settings), _store, _logging),
        new GameSaves(_store, new EphemeralDataProtectionProvider()), _clock, new QuietNotifier(), _logging, _ => { });

    [Fact]
    public async Task A_game_that_needs_one_player_deals_a_lone_player_in_and_names_their_bet_after_its_kind()
    {
        var table = NewTable(minPlayers: 1);
        Assert.True((await table.SitAsync(Ann, "Ann", null)).Ok);

        await table.TickAsync(casinoOpen: true);

        Assert.True(table.Summary.HandRunning);
        Assert.Equal(990, _database.Repo.Users[Ann.ToString()].Tokens);
        Assert.Equal([new Stake("bjtable:1:1", Ann.ToString(), 10)], _store.Stakes);
        Assert.Contains(_logging.Lines, l => l.Message == "WebBlackjackTable: took 10 tokens from user 1, table 1, hand 1");
        Assert.Equal(TableGameKind.Blackjack, Assert.IsType<TableSnapshot>(Snapshot(table)).Kind);
    }

    [Fact]
    public async Task A_game_that_needs_two_players_waits_for_the_second_one()
    {
        var table = NewTable(minPlayers: 2);
        await table.SitAsync(Ann, "Ann", null);

        await table.TickAsync(casinoOpen: true);

        Assert.False(table.Summary.HandRunning);
        Assert.Empty(_store.Stakes);

        await table.SitAsync(Bob, "Bob", null);
        await table.TickAsync(casinoOpen: true);

        Assert.True(table.Summary.HandRunning);
        Assert.Equal(2, _store.Stakes.Count);
    }

    private static TableSnapshot Snapshot(Table table) => table.Snapshot();

    private sealed class BetEachGame(int minPlayers) : ITableGame
    {
        private int[] _dealt = [];

        public string Name => "Test";
        public TableGameKind Kind => TableGameKind.Blackjack;
        public int MaxSeats => 3;
        public int MinPlayers => minPlayers;
        public long MinBalance => 10;
        public long MaxStake => 10;
        public bool IsRunning { get; private set; }
        public int? SeatToAct => IsRunning ? _dealt[0] : null;
        public IReadOnlyDictionary<int, long>? Winnings => null;

        public IReadOnlyDictionary<int, long> Deal(IReadOnlyList<DealtSeat> seats)
        {
            _dealt = [.. seats.Select(s => s.Seat)];
            IsRunning = true;
            return seats.ToDictionary(s => s.Seat, _ => 10L);
        }

        public void Cancel() => IsRunning = false;
        public ActionQuote Price(int seat, TableAction action) => new(TableRefusal.NotAllowed, 0);
        public bool Act(int seat, TableAction action) => false;
        public TableAction TimeoutAction(int seat) => new("stand");
        public TableAction AiAction(int seat) => new("stand");
        public bool Forfeit(int seat) => false;
        public void LimitStake(int seat, long tokensLeft)
        {
        }

        public GameSnapshot Snapshot() => new PokerGameSnapshot(-1, -1, null);
        public void Restore(GameSnapshot snapshot) => throw new NotSupportedException();
        public HandView? View(int? viewerSeat) => null;
    }

    private sealed class QuietNotifier : ITableNotifier
    {
        public Task TablesChangedAsync(IReadOnlyList<TableSummary> tables) => Task.CompletedTask;

        public Task TableUpdatedAsync(int tableId, IReadOnlyDictionary<ulong, TableView?> views) => Task.CompletedTask;
    }
}
