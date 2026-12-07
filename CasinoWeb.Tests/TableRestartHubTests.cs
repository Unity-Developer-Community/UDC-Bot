using System.Collections.Concurrent;
using CasinoWeb.Hubs;
using CasinoWeb.Tables;
using CasinoWeb.Tests.Poker;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace CasinoWeb.Tests;

/// <summary>
/// A table and its hand over a restart, with real SignalR clients: two <see cref="CasinoWebFactory"/> instances share one fake
/// database, saved games and key ring, the second one standing for the new process (AC3, AC13). Ann sits at seat 0 and Bob at
/// seat 1 of a 5/10 table; the rigged deck gives Ann aces and Bob kings.
/// </summary>
public sealed class TableRestartHubTests : IAsyncDisposable
{
    private const string Ann = "1001";
    private const string Bob = "1002";
    private const string Cid = "1003";
    private const long BigBlind = 10;

    private static readonly CardDto[] AnnCards = [new("A", "clubs"), new("A", "diamonds")];

    private readonly List<CasinoWebFactory> _factories = [new()];
    private readonly List<HubConnection> _connections = [];

    private CasinoWebFactory Factory => _factories[^1];

    public async ValueTask DisposeAsync()
    {
        foreach (var connection in _connections)
            await connection.DisposeAsync();
        foreach (var factory in Enumerable.Reverse(_factories))
            factory.Dispose();
    }

    private sealed class Player(string id, string cookie)
    {
        public string Id { get; } = id;

        public string Cookie { get; } = cookie;

        public HubConnection Connection { get; set; } = null!;

        public ConcurrentQueue<TableUpdateDto> Updates { get; } = new();

        public Task<TableCallDto> Call(string method, params object?[] args) => Connection.InvokeCoreAsync<TableCallDto>(method, args);

        public Task<HubState> State() => Connection.InvokeCoreAsync<HubState>(nameof(CasinoHub.GetState), []);
    }

    private async Task<Player> ConnectAsync(string id)
    {
        var player = new Player(id, await Factory.LogInAsAsync(id));
        var connection = Factory.CreateHubConnection(player.Cookie);
        connection.On<TableUpdateDto>("TableUpdated", player.Updates.Enqueue);
        _connections.Add(connection);
        await connection.StartAsync();
        player.Connection = connection;
        return player;
    }

    private static async Task<T> WaitAsync<T>(Func<T?> probe)
        where T : class
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            if (probe() is { } found)
                return found;
            await Task.Delay(10);
        }

        throw new TimeoutException("The expected push never arrived.");
    }

    private static Task<TableUpdateDto> UpdateWhereAsync(Player player, Func<TableViewDto, bool> match) =>
        WaitAsync(() => player.Updates.ToArray().FirstOrDefault(u => u.View is { } view && match(view)));

    private Task TickAsync(TimeSpan? advance = null)
    {
        if (advance is { } by)
            Factory.Clock.Advance(by);
        return Factory.Services.GetRequiredService<TableService>().TickAsync();
    }

    /// <summary>The first process: Ann opens a table, Bob sits, the hand is dealt and Ann calls.</summary>
    private async Task<(Player Ann, Player Bob)> StartHandAsync()
    {
        var ann = await ConnectAsync(Ann);
        var bob = await ConnectAsync(Bob);
        Factory.PokerDecks.Enqueue(HoldemTestKit.Deck(0, 2, null, "2h 7s 9h Js 3d"));
        Assert.Equal("ok", (await ann.Call(nameof(CasinoHub.TableCreate), "poker", BigBlind)).Status);
        Assert.Equal("ok", (await bob.Call(nameof(CasinoHub.TableSit), 1, (int?)null)).Status);
        await TickAsync();
        await UpdateWhereAsync(ann, view => view.HandRunning);
        Factory.Clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("ok", (await ann.Call(nameof(CasinoHub.PokerAct), "call", 0L)).Status);
        return (ann, bob);
    }

    /// <summary>Stops the running casino's tables as a graceful stop does (a crash skips that), then starts the next process.</summary>
    private async Task RestartAsync(bool gracefully)
    {
        if (gracefully)
            await Factory.Services.GetRequiredService<TableService>().StopAsync();
        var next = Factory.Restart();
        foreach (var connection in _connections)
            await connection.DisposeAsync();
        _connections.Clear();
        Factory.Dispose();
        _factories.Add(next);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_table_and_its_hand_survive_a_restart_and_the_seated_player_gets_them_pushed_when_back(bool gracefully)
    {
        await StartHandAsync();
        await RestartAsync(gracefully);

        Assert.Equal(1, Assert.Single(Factory.Services.GetRequiredService<TableService>().List()).Id);
        var ann = await ConnectAsync(Ann);

        // The first connection brings the seat back and pushes the view, with a fresh turn clock for Bob (who acts next).
        var pushed = (await UpdateWhereAsync(ann, view => view.HandRunning && view.Seats.All(s => !s.Away || s.Seat == 1))).View!;
        Assert.Equal((0, 2), (pushed.MySeat, pushed.Seats.Count));
        Assert.Equal(AnnCards, pushed.Hand!.Seats.Single(s => s.Seat == 0).HoleCards);
        Assert.Equal(10, pushed.Hand.Seats.Single(s => s.Seat == 0).Committed);
        Assert.Equal(1, pushed.TurnSeat);
        Assert.Null(pushed.TurnSecondsLeft);

        var state = (await ann.State()).Tables.Table!;
        Assert.Equal(1, state.Id);
        Assert.Equal(990, Factory.Database.Repo.Users[Ann].Tokens);
        Assert.Equal(990, Factory.Database.Repo.Users[Bob].Tokens);
    }

    [Fact]
    public async Task The_hand_is_played_on_after_the_restart_and_paid_once()
    {
        await StartHandAsync();
        await RestartAsync(gracefully: false);
        var ann = await ConnectAsync(Ann);
        var bob = await ConnectAsync(Bob);
        var pushed = await UpdateWhereAsync(bob, view => view.TurnSeat == 1 && view.TurnSecondsLeft == 30);
        Assert.True(pushed.View!.HandRunning);

        // Heads-up from here on: Bob checks his option, then each street is checked down.
        var view = pushed.View;
        while (view.HandRunning)
        {
            Factory.Clock.Advance(TimeSpan.FromSeconds(1));
            var actor = view.TurnSeat == 0 ? ann : bob;
            var result = await actor.Call(nameof(CasinoHub.PokerAct), "check", 0L);
            if (result.Status != "ok")
                result = await actor.Call(nameof(CasinoHub.PokerAct), "call", 0L);
            Assert.Equal("ok", result.Status);
            view = result.View!;
        }

        Assert.Equal(1010, Factory.Database.Repo.Users[Ann].Tokens);
        Assert.Equal(990, Factory.Database.Repo.Users[Bob].Tokens);
        Assert.Empty(Factory.Store.Stakes);
        Assert.Equal(2, Factory.Database.Repo.Transactions.Count(t => t.Kind == DiscordBot.Domain.TransactionKind.Game));
    }

    [Fact]
    public async Task A_watcher_sends_TableWatch_again_after_the_restart_and_gets_the_view_without_hole_cards()
    {
        await StartHandAsync();
        var cid = await ConnectAsync(Cid);
        Assert.Equal("ok", (await cid.Call(nameof(CasinoHub.TableWatch), 1)).Status);
        await RestartAsync(gracefully: true);

        var back = await ConnectAsync(Cid);
        var watched = await back.Call(nameof(CasinoHub.TableWatch), 1);

        Assert.Equal("ok", watched.Status);
        Assert.Null(watched.View!.MySeat);
        Assert.True(watched.View.HandRunning);
        Assert.Equal(2, watched.View.Seats.Count);
        Assert.All(watched.View.Hand!.Seats, seat => Assert.Null(seat.HoleCards));
        var lobby = await back.Connection.InvokeCoreAsync<TableSummaryDto[]>(nameof(CasinoHub.TablesList), []);
        Assert.Equal(new TableSummaryDto(1, "poker", new StakesDto(5, 10, 100, 1000), 2, 6, true), Assert.Single(lobby));
    }

    [Fact]
    public async Task A_restored_member_is_still_seated_so_a_second_seat_is_refused()
    {
        await StartHandAsync();
        await RestartAsync(gracefully: true);
        var ann = await ConnectAsync(Ann);

        Assert.Equal("alreadySeated", (await ann.Call(nameof(CasinoHub.TableCreate), "poker", BigBlind)).Status);
        Assert.Equal("alreadySeated", (await ann.Call(nameof(CasinoHub.TableWatch), 2)).Status);
    }
}
