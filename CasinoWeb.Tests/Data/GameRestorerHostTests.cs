using CasinoWeb.Games;
using DiscordBot.Domain;
using Microsoft.Extensions.DependencyInjection;

namespace CasinoWeb.Tests.Data;

/// <summary>The restorer runs as part of the real host's start, before the first request.</summary>
public sealed class GameRestorerHostTests
{
    [Fact]
    public void The_host_start_creates_the_tables_and_gives_back_the_bets_a_crash_left()
    {
        using var factory = new CasinoWebFactory();
        factory.Database.Repo.Users["1"] = new CasinoUser { UserID = "1", Tokens = 970 };
        factory.Store.Hold("1", "poker:2:5", 30);
        factory.Store.Games["blackjack:old"] = new CasinoWeb.Data.SavedGame("blackjack:old", [1], DateTimeOffset.UtcNow);

        _ = factory.Services; // builds and starts the host

        Assert.True(factory.Store.TablesEnsured);
        Assert.Empty(factory.Store.Stakes);
        Assert.Equal(1000, factory.Database.Repo.Users["1"].Tokens);
        Assert.Empty(factory.Store.Games);
        Assert.Contains(factory.Logs.Lines, l => l.Message.Contains("gave back 30 tokens to user 1, game poker:2:5"));
    }

    [Fact]
    public void The_web_slots_ledger_is_built_by_the_container()
    {
        using var factory = new CasinoWebFactory();

        Assert.NotNull(factory.Services.GetRequiredService<WebSlotsLedger>());
    }
}
