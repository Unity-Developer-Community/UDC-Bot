using CasinoWeb.Auth;
using CasinoWeb.Configuration;
using CasinoWeb.Data;
using CasinoWeb.Games;
using CasinoWeb.Tables;
using CasinoWeb.Tokens;
using DiscordBot.Domain;
using DiscordBot.Services;
using DiscordBot.Services.Fun.Casino;
using DiscordBot.Services.Logging;
using DiscordBot.Settings;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;

namespace CasinoWeb.Hubs;

public static class HubSetup
{
    public const string HubPath = "/hub/casino";

    public static IServiceCollection AddCasinoHub(this IServiceCollection services)
    {
        // First, so the saved tables are back and the bets nobody holds are given back before any request or sweeper runs.
        services.AddHostedService<GameRestorer>();
        services.AddSingleton<ActionRateLimiter>();
        // The bot's ledger keeps the jackpot; the web one records each bet in play through the store. The bot itself keeps CasinoSlotsLedger.
        services.AddSingleton<CasinoSlotsLedger>();
        services.AddSingleton<WebSlotsLedger>();
        // The offers are served from memory and also saved, so a restart gives them back (GameRestorer).
        services.AddSingleton<ISlotsHoldStore, WebSlotsHoldStore>();
        // No renderer: the browser animates the reels, so a spin returns no GIF.
        services.AddSingleton(sp => new SlotsService(
            sp.GetRequiredService<WebSlotsLedger>(),
            new SecureSlotRandom(),
            renderer: null,
            sp.GetRequiredService<ILoggingService>(),
            TimeProvider.System,
            sp.GetRequiredService<ISlotsHoldStore>()));
        // A fresh shuffled game per hand; the tests replace it to deal fixed cards.
        services.AddSingleton<Func<Blackjack>>(_ => () => new Blackjack());
        services.AddSingleton<WebBlackjackService>();
        services.AddHostedService<BlackjackSweeper>();
        services.AddCasinoTables();
        services.AddCasinoTokens();
        services.AddSlotsAnnouncements();
        services.AddSignalR(options => options.AddFilter<CasinoHubFilter>());
        return services;
    }

    /// <summary>Gifts, the token history and the leaderboards, which name members from what the bot stored on the accounts.</summary>
    private static IServiceCollection AddCasinoTokens(this IServiceCollection services)
    {
        services.AddSingleton<MemberDirectory>();
        services.AddSingleton<TransactionFormatter>();
        services.AddSingleton<TokenGiftService>();
        services.AddSingleton<TokenHistoryService>();
        services.AddSingleton<LeaderboardService>();
        return services;
    }

    /// <summary>The tables of every game; they push to the browsers through <see cref="HubTableNotifier"/>.</summary>
    private static IServiceCollection AddCasinoTables(this IServiceCollection services)
    {
        services.AddSingleton<PresenceTracker>();
        services.AddSingleton<GameSaves>();
        services.AddSingleton<TableLedger>();
        services.AddSingleton<ITableNotifier, HubTableNotifier>();
        // A fresh game per table; the tests replace it to deal fixed cards.
        services.AddSingleton<Func<TableGameKind, TableStakes, ITableGame>>(_ => (kind, stakes) => kind switch
        {
            TableGameKind.Poker => new PokerTableGame(stakes),
            TableGameKind.Blackjack => new BlackjackTableGame(stakes),
            TableGameKind.RockPaperScissors => new RpsTableGame(stakes),
            _ => throw new NotSupportedException($"There is no table game for {kind}"),
        });
        services.AddSingleton<TableService>();
        services.AddHostedService<TablesSweeper>();
        return services;
    }

    /// <summary>
    /// Big wins go to a Discord webhook with a picture drawn here. The pieces stay idle when no webhook is configured
    /// (Development only): the renderer loads its art on first use and the warm-up does nothing.
    /// </summary>
    private static IServiceCollection AddSlotsAnnouncements(this IServiceCollection services)
    {
        // The bot's settings copy only moves the art folder: the renderer reads nothing else, and the bot's own ./Assets stays the bot's.
        services.AddSingleton(sp => new SlotsRenderer(new BotSettings { AssetsRootPath = sp.GetRequiredService<IOptions<CasinoHostOptions>>().Value.AssetsPath }));
        services.AddHostedService<SlotsPictureWarmUp>();
        services.AddSingleton<SlotsWinAnnouncer>();
        // RemoveAllLoggers: the factory logs every request address at Information level, and a webhook address carries its token.
        services.AddHttpClient(SlotsWinAnnouncer.HttpClientName, client =>
            {
                client.Timeout = TimeSpan.FromSeconds(10);
                client.DefaultRequestHeaders.UserAgent.ParseAdd("UDC-Casino (https://github.com/Unity-Developer-Community/UDC-Bot)");
            })
            .RemoveAllLoggers();
        return services;
    }

    /// <summary>
    /// Refuses a hub request whose <c>Origin</c> is another site, and a WebSocket upgrade without one. Browsers always send
    /// it on a WebSocket, so only a non-browser client lacks it, and that one has no cookie to ride on.
    /// </summary>
    public static IApplicationBuilder UseHubOriginCheck(this IApplicationBuilder app) => app.UseWhen(
        context => context.Request.Path.StartsWithSegments("/hub"),
        branch => branch.Use(async (context, next) =>
        {
            var origin = context.Request.Headers.Origin.ToString();
            var publicOrigin = context.RequestServices.GetRequiredService<IOptions<CasinoHostOptions>>().Value.PublicOriginUri;
            var allowed = origin.Length > 0
                ? OriginPolicy.IsOwnOrigin(origin, publicOrigin)
                : !context.WebSockets.IsWebSocketRequest;
            if (!allowed)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            await next(context);
        }));
}
