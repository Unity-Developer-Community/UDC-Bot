using System.Text.Json;
using System.Text.Json.Serialization;
using CasinoWeb.Configuration;
using CasinoWeb.Data;
using CasinoWeb.Games.Poker;
using CasinoWeb.Tables;
using DiscordBot.Domain;
using DiscordBot.Services.Fun.Casino;
using DiscordBot.Settings;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;

namespace CasinoWeb.Tests.Tables;

/// <summary>
/// What survives a restart of the casino: the database (balances, bets in play, saved games), the key ring, the clock and the
/// log. <see cref="StartAsync"/> builds a new <see cref="Casino"/> over it, as a new process does, and runs its restore.
/// Dropping a <see cref="Casino"/> without stopping it is a crash.
/// </summary>
internal sealed class SharedStorage
{
    public const long Start = 1000;

    public SharedStorage()
    {
        Store = new FakeWebCasinoStore(Database.Repo);
    }

    public FakeCasinoDatabase Database { get; } = new();

    public FakeWebCasinoStore Store { get; }

    public FakeTimeProvider Clock { get; } = new(DateTimeOffset.UtcNow);

    public RecordingLoggingService Logging { get; } = new();

    /// <summary>Replace it to restart under other Data Protection keys.</summary>
    public IDataProtectionProvider Keys { get; set; } = new EphemeralDataProtectionProvider();

    /// <summary>The cards of the next hands (see <see cref="Poker.HoldemTestKit.Deck"/>); a shuffled deck when empty.</summary>
    public Queue<List<Card>> Decks { get; } = new();

    public BotSettings Settings { get; } = new() { Casino = new CasinoSettings { Enabled = true, StartingTokens = Start } };

    public CasinoHostOptions Host { get; } = new() { AllowAiSeats = true };

    public long BalanceOf(ulong user) => Database.Repo.Users[user.ToString()].Tokens;

    public List<TokenTransaction> GameTransactions => Database.Repo.Transactions.Where(t => t.Kind == TransactionKind.Game).ToList();

    public async Task<Casino> StartAsync()
    {
        var casino = new Casino(this);
        await casino.Restorer.StartAsync(CancellationToken.None);
        return casino;
    }
}

/// <summary>One run of the casino's poker side: its services and the pushes it sent.</summary>
internal sealed class Casino
{
    public Casino(SharedStorage storage)
    {
        Saves = new GameSaves(storage.Store, storage.Keys);
        var ledger = new TableLedger(new CasinoService(storage.Database, storage.Logging, storage.Settings), storage.Store, storage.Logging);
        Tables = new TableService(
            ledger, Saves, storage.Settings, Options.Create(storage.Host), storage.Clock, storage.Logging, new PresenceTracker(), Notifier,
            stakes => new PokerTableGame(stakes, () => storage.Decks.Count > 0 ? storage.Decks.Dequeue() : HoldemDeck.Shuffled()));
        Restorer = new GameRestorer(storage.Store, Saves, Tables, storage.Logging);
    }

    public RecordingNotifier Notifier { get; } = new();

    public GameSaves Saves { get; }

    public TableService Tables { get; }

    public GameRestorer Restorer { get; }

    public async Task<TableView> ViewOf(ulong user) => (await Tables.GetSeatedViewAsync(user))!;

    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    /// <summary>A view as text, to compare two views whose lists are not the same objects.</summary>
    public static string Show(TableView view) => JsonSerializer.Serialize(
        new { view.Id, view.Stakes, view.Seats, view.HandRunning, Hand = view.Hand as PokerHandView, view.TurnSeat, view.TurnSecondsLeft, view.NextHandSecondsLeft, view.MySeat }, Json);

    /// <summary>The hand of a view as text, whatever the clocks around it say.</summary>
    public static string ShowHand(TableView view) => JsonSerializer.Serialize(view.Hand as PokerHandView, Json);

    public sealed class RecordingNotifier : ITableNotifier
    {
        public List<(int TableId, IReadOnlyDictionary<ulong, TableView?> Views)> Updates { get; } = [];

        public Task TablesChangedAsync(IReadOnlyList<TableSummary> tables) => Task.CompletedTask;

        public Task TableUpdatedAsync(int tableId, IReadOnlyDictionary<ulong, TableView?> views)
        {
            Updates.Add((tableId, views));
            return Task.CompletedTask;
        }
    }
}
