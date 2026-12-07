using CasinoWeb.Hubs;
using DiscordBot.Domain;
using Microsoft.AspNetCore.SignalR.Client;

namespace CasinoWeb.Tests;

/// <summary>
/// A blackjack hand and a slots hold offer over a restart, with real SignalR clients: two <see cref="CasinoWebFactory"/>
/// instances share one fake database, saved games and key ring, the second one standing for the new process (AC9, AC10, AC13).
/// The pages need nothing new: the hand and the offer keep their ids, so the client's next call is the same call.
/// </summary>
public sealed class GameRestartHubTests : IAsyncDisposable
{
    private const string Ann = "1001";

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

    private async Task<HubConnection> ConnectAsync(string id)
    {
        var connection = Factory.CreateHubConnection(await Factory.LogInAsAsync(id));
        _connections.Add(connection);
        await connection.StartAsync();
        return connection;
    }

    private async Task RestartAsync()
    {
        var next = Factory.Restart();
        foreach (var connection in _connections)
            await connection.DisposeAsync();
        _connections.Clear();
        Factory.Dispose();
        _factories.Add(next);
    }

    private static int StopOf(int reel, SlotSymbol symbol) => SlotMachine.Reels[reel].ToList().IndexOf(symbol);

    [Fact]
    public async Task A_blackjack_hand_is_still_there_after_a_restart_and_plays_on_with_the_same_deck()
    {
        var before = await ConnectAsync(Ann);
        Factory.BlackjackDecks.Enqueue(RiggedBlackjack.Cards(2, 10, 3, 7, 4, 6));
        var deal = await before.InvokeAsync<BlackjackPlayDto>(nameof(CasinoHub.BlackjackDeal), 100L);
        var hit = await before.InvokeAsync<BlackjackPlayDto>(nameof(CasinoHub.BlackjackAct), "hit");
        Assert.Equal(["2", "3", "4"], hit.Hand!.Player.Select(c => c.Rank));

        await RestartAsync();
        var after = await ConnectAsync(Ann);

        // The page asks for its state again and finds the same hand, with the bet still taken.
        var state = await after.InvokeAsync<HubState>(nameof(CasinoHub.GetState));
        Assert.Equal(deal.Hand!.HandId, state.Blackjack.Hand!.HandId);
        Assert.Equal(["2", "3", "4"], state.Blackjack.Hand.Player.Select(c => c.Rank));
        Assert.Equal(CasinoWebFactory.StartingTokens - 100, state.Balance);

        var next = await after.InvokeAsync<BlackjackPlayDto>(nameof(CasinoHub.BlackjackAct), "hit");
        Assert.Equal(["2", "3", "4", "6"], next.Hand!.Player.Select(c => c.Rank));
        var stand = await after.InvokeAsync<BlackjackPlayDto>(nameof(CasinoHub.BlackjackAct), "stand");

        Assert.Equal("ok", stand.Status);
        Assert.Equal("loss", stand.Hand!.Result);
        Assert.Equal(CasinoWebFactory.StartingTokens - 100, stand.Balance);
        Assert.Empty(Factory.Store.Stakes);
        Assert.Empty(Factory.Store.Games);
        Assert.Equal(-100, Assert.Single(Factory.Database.Repo.Transactions, t => t.Kind == TransactionKind.Game).Amount);
    }

    [Fact]
    public async Task A_slots_hold_offer_is_still_there_after_a_restart_and_is_spent_once_with_the_id_the_page_holds()
    {
        var before = await ConnectAsync(Ann);
        Factory.SlotRandom.Enqueue(StopOf(0, SlotSymbol.Cherry), StopOf(1, SlotSymbol.Lemon), StopOf(2, SlotSymbol.Grape), 0);
        var spin = await before.InvokeAsync<SlotsPlayDto>(nameof(CasinoHub.SlotsSpin), 10);
        var offer = spin.Hold!;
        await before.InvokeAsync<SlotsHoldDto?>(nameof(CasinoHub.SlotsToggleHold), offer.OfferId, 0);

        await RestartAsync();
        var after = await ConnectAsync(Ann);

        var toggled = await after.InvokeAsync<SlotsHoldDto?>(nameof(CasinoHub.SlotsToggleHold), offer.OfferId, 1);
        Assert.Equal([true, true, false], toggled!.Held);
        await after.InvokeAsync<SlotsHoldDto?>(nameof(CasinoHub.SlotsToggleHold), offer.OfferId, 1);
        Factory.SlotRandom.Enqueue(StopOf(1, SlotSymbol.Cherry), StopOf(2, SlotSymbol.Lemon));
        var respin = await after.InvokeAsync<SlotsPlayDto>(nameof(CasinoHub.SlotsRespin), offer.OfferId);

        Assert.Equal("ok", respin.Status);
        Assert.Equal(20, respin.Payout);
        var again = await after.InvokeAsync<SlotsPlayDto>(nameof(CasinoHub.SlotsRespin), offer.OfferId);
        Assert.Equal("noHold", again.Status);
        Assert.Empty(Factory.Store.Games);
    }
}
