using System.Text.Json;
using System.Text.Json.Serialization;
using CasinoWeb.Configuration;
using CasinoWeb.Data;
using CasinoWeb.Games;
using CasinoWeb.Games.Poker;
using CasinoWeb.Games.Rps;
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

    /// <summary>The decks of the next blackjack table hands, top card first; a shuffled deck when empty.</summary>
    public Queue<Card[]> BlackjackTableDecks { get; } = new();

    /// <summary>What the AI seat of the next Rock Paper Scissors turns chooses; random when empty.</summary>
    public Queue<RpsChoice> RpsAiChoices { get; } = new();

    /// <summary>The cards of the next blackjack hands, one array per hand (see <see cref="RiggedBlackjack"/>); a shuffled deck when empty.</summary>
    public Queue<Card[]> BlackjackDecks { get; } = new();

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
        var casinoService = new CasinoService(storage.Database, storage.Logging, storage.Settings);
        var ledger = new TableLedger(casinoService, storage.Store, storage.Logging);
        Tables = new TableService(
            ledger, Saves, storage.Settings, Options.Create(storage.Host), storage.Clock, storage.Logging, new PresenceTracker(), Notifier,
            (kind, stakes) => kind switch
            {
                TableGameKind.Blackjack => new BlackjackTableGame(stakes, players => storage.BlackjackTableDecks.TryDequeue(out var cards) ? cards : BlackjackTableGame.ShuffledDeck(players)),
                TableGameKind.RockPaperScissors => new RpsTableGame(stakes, () => storage.RpsAiChoices.TryDequeue(out var choice) ? choice : (RpsChoice)Random.Shared.Next(3)),
                _ => new PokerTableGame(stakes, () => storage.Decks.Count > 0 ? storage.Decks.Dequeue() : HoldemDeck.Shuffled()),
            });
        Blackjack = new WebBlackjackService(
            casinoService, storage.Store, Saves, storage.Settings, storage.Logging, storage.Clock,
            () => storage.BlackjackDecks.TryDequeue(out var cards) ? new RiggedBlackjack(cards) : new Blackjack());
        var slotsLedger = new WebSlotsLedger(new CasinoSlotsLedger(casinoService, storage.Database), casinoService, storage.Store, storage.Logging);
        Slots = new SlotsService(slotsLedger, SlotRandom, null, storage.Logging, storage.Clock, new WebSlotsHoldStore(Saves, storage.Clock));
        Restorer = new GameRestorer(storage.Store, Saves, Tables, Blackjack, Slots, storage.Clock, storage.Logging);
    }

    public WebBlackjackService Blackjack { get; }

    public SlotsService Slots { get; }

    public ScriptedSlotRandom SlotRandom { get; } = new();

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
