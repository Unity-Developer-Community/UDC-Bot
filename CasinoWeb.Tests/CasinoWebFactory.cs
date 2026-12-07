using System.Net;
using System.Net.Http.Json;
using System.Web;
using AspNet.Security.OAuth.Discord;
using CasinoWeb.Auth;
using CasinoWeb.Data;
using CasinoWeb.Games;
using CasinoWeb.Games.Poker;
using CasinoWeb.Games.Rps;
using CasinoWeb.Hubs;
using CasinoWeb.Tables;
using DiscordBot.Domain;
using DiscordBot.Services;
using DiscordBot.Services.Fun.Casino;
using DiscordBot.Services.Logging;
using DiscordBot.Settings;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace CasinoWeb.Tests;

/// <summary>The real casino app with Discord, the database and the clock replaced.</summary>
public sealed class CasinoWebFactory : WebApplicationFactory<Program>
{
    public const string PublicOrigin = "https://casino.test";
    public const ulong GuildId = 777;
    public const long StartingTokens = 1000;

    /// <summary>A valid webhook address whose token must never reach a log line.</summary>
    public const string WebhookToken = "fake-webhook-token_123";
    public const string WebhookUrl = "https://discord.com/api/webhooks/9876543210/" + WebhookToken;

    public string KeysPath { get; }
    public string WebRootPath { get; }
    public FakeDiscordHandler Discord { get; } = new();
    public FakeCasinoDatabase Database { get; }
    public FakeWebCasinoStore Store { get; }
    public FakeSlotsLedger SlotsLedger { get; } = new();
    public ScriptedSlotRandom SlotRandom { get; } = new();
    public FakeTimeProvider Clock { get; }
    public FakeWebhookHandler Webhook { get; } = new();
    public FakeSlotsRenderer Renderer { get; } = new();
    public CapturingLoggerProvider Logs { get; } = new();

    /// <summary>Set before the first request, when the host is built. Production, like the real deploy, unless a test needs Development.</summary>
    public string Environment { get; set; } = "Production";
    public string? AnnouncementWebhookUrl { get; set; } = WebhookUrl;

    /// <summary>How long the announcement client waits for the webhook; a test of a webhook that never answers shortens it.</summary>
    public TimeSpan? WebhookTimeout { get; set; }

    /// <summary>The cards of the next blackjack hands, one array per hand; a random deck when empty.</summary>
    public Queue<Card[]> BlackjackDecks { get; } = new();

    /// <summary>The cards of the next poker hands, one list per hand (see <c>HoldemTestKit.Deck</c>); a shuffled deck when empty.</summary>
    public Queue<List<Card>> PokerDecks { get; } = new();

    /// <summary>The decks of the next blackjack table hands, top card first; a shuffled deck when empty.</summary>
    public Queue<Card[]> BlackjackTableDecks { get; } = new();

    /// <summary>What the AI seat of the next Rock Paper Scissors turns chooses; random when empty.</summary>
    public Queue<RpsChoice> RpsAiChoices { get; } = new();

    /// <summary>Set before the first request, when the host is built.</summary>
    public bool AllowAiSeats { get; set; }
    public BotSettings BotSettings { get; } = new()
    {
        GuildId = GuildId,
        DbConnectionString = "unused",
        Casino = new CasinoSettings { Enabled = true, StartingTokens = StartingTokens },
    };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(Environment);
        builder.ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Trace).AddProvider(Logs));
        builder.UseWebRoot(WebRootPath);
        builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Casino:PublicOrigin"] = PublicOrigin,
            ["Casino:KeysPath"] = KeysPath,
            ["Discord:ClientId"] = "client-id",
            ["Discord:ClientSecret"] = "client-secret",
            // Always set, so a developer's user-secrets webhook never leaks into the tests.
            ["Casino:AnnouncementWebhookUrl"] = AnnouncementWebhookUrl ?? string.Empty,
            ["Casino:AllowAiSeats"] = AllowAiSeats ? "true" : "false",
        }));
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<BotSettings>();
            services.AddSingleton(BotSettings);
            services.RemoveAll<ICasinoDatabase>();
            services.AddSingleton<ICasinoDatabase>(Database);
            services.RemoveAll<IWebCasinoStore>();
            services.AddSingleton<IWebCasinoStore>(Store);
            // The slots rules and settlement run for real; only the balance, the dice and the clock are the test's.
            services.RemoveAll<SlotsService>();
            services.AddSingleton(sp => new SlotsService(SlotsLedger, SlotRandom, null, sp.GetRequiredService<ILoggingService>(), Clock, sp.GetRequiredService<ISlotsHoldStore>()));
            services.RemoveAll<Func<Blackjack>>();
            services.AddSingleton<Func<Blackjack>>(_ => () => BlackjackDecks.TryDequeue(out var cards) ? new RiggedBlackjack(cards) : new Blackjack());
            services.RemoveAll<Func<TableGameKind, TableStakes, ITableGame>>();
            services.AddSingleton<Func<TableGameKind, TableStakes, ITableGame>>(_ => (kind, stakes) => kind switch
            {
                TableGameKind.Blackjack => new BlackjackTableGame(stakes, players => BlackjackTableDecks.TryDequeue(out var cards) ? cards : BlackjackTableGame.ShuffledDeck(players)),
                TableGameKind.RockPaperScissors => new RpsTableGame(stakes, () => RpsAiChoices.TryDequeue(out var choice) ? choice : (RpsChoice)Random.Shared.Next(3)),
                _ => new PokerTableGame(stakes, () => PokerDecks.TryDequeue(out var cards) ? cards : HoldemDeck.Shuffled()),
            });
            // The tables' clocks move only when a test ticks them (TableService.TickAsync), not on a real second.
            services.Remove(services.Single(d => d.ImplementationType == typeof(TablesSweeper)));
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);

            services.Configure<DiscordAuthenticationOptions>(DiscordAuthenticationDefaults.AuthenticationScheme,
                options => options.BackchannelHttpHandler = Discord);
            services.AddHttpClient(nameof(IGuildMembershipChecker)).ConfigurePrimaryHttpMessageHandler(() => Discord);

            // No picture drawing on the test machine and no warm-up racing the tests: the warm-up has its own test.
            services.RemoveAll<SlotsRenderer>();
            services.AddSingleton<SlotsRenderer>(Renderer);
            services.Remove(services.Single(d => d.ImplementationType == typeof(SlotsPictureWarmUp)));
            var webhookClient = services.AddHttpClient(SlotsWinAnnouncer.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => Webhook);
            if (WebhookTimeout is { } timeout)
                webhookClient.ConfigureHttpClient(client => client.Timeout = timeout);
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (!disposing)
            return;
        // The key ring of a restarted casino is the next one's too: the last factory to be disposed deletes it.
        foreach (var folder in _keysHandedOver ? new[] { WebRootPath } : [KeysPath, WebRootPath])
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
        }
    }

    private bool _keysHandedOver;

    /// <param name="withClient">Whether the web root holds a built client; false is a checkout that never ran <c>npm run build</c>.</param>
    public CasinoWebFactory(bool withClient = true)
        : this(null, withClient)
    {
    }

    private CasinoWebFactory(CasinoWebFactory? previous, bool withClient = true)
    {
        Database = previous?.Database ?? new FakeCasinoDatabase();
        Store = previous?.Store ?? new FakeWebCasinoStore(Database.Repo);
        Clock = previous?.Clock ?? new FakeTimeProvider(DateTimeOffset.UtcNow);
        KeysPath = previous?.KeysPath ?? Directory.CreateTempSubdirectory().FullName;
        if (previous is not null)
        {
            previous._keysHandedOver = true;
        }

        WebRootPath = Directory.CreateTempSubdirectory().FullName;
        if (withClient)
            File.WriteAllText(Path.Combine(WebRootPath, "index.html"), ClientHtml);
    }

    /// <summary>
    /// A new casino process over what this one leaves: the same database, saved games, key ring and clock. Dispose this one
    /// (or stop its tables, to model a graceful stop) before using the new one; dropping it without a stop is a crash.
    /// </summary>
    public CasinoWebFactory Restart() => new(this);

    public const string ClientHtml = "<!doctype html><title>client</title>";

    /// <summary>A browser: keeps cookies, does not follow redirects so a test can read them.</summary>
    public HttpClient CreateBrowser() => CreateClient(new WebApplicationFactoryClientOptions
    {
        AllowAutoRedirect = false,
        BaseAddress = new Uri(PublicOrigin),
    });

    /// <summary>Goes through the login redirect and the OAuth callback, and returns the callback's response.</summary>
    public static async Task<HttpResponseMessage> LogInAsync(HttpClient browser, string? returnUrl = null)
    {
        var start = await browser.GetAsync(returnUrl is null ? "/login" : $"/login?returnUrl={Uri.EscapeDataString(returnUrl)}");
        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);
        var state = HttpUtility.ParseQueryString(start.Headers.Location!.Query)["state"];
        return await browser.GetAsync($"/signin-discord?code=the-code&state={Uri.EscapeDataString(state!)}");
    }

    /// <summary>Logs in as another Discord account and returns the cookie to connect with.</summary>
    public async Task<string> LogInAsAsync(string discordUserId)
    {
        Discord.LoginUserId = discordUserId;
        var callback = await LogInAsync(CreateBrowser());
        var cookie = callback.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("udc_casino=", StringComparison.Ordinal));
        return cookie[..cookie.IndexOf(';')];
    }

    /// <summary>A hub connection over the test server, signed in with <paramref name="cookie"/>. The caller starts and disposes it.</summary>
    public HubConnection CreateHubConnection(string cookie) => new HubConnectionBuilder()
        .WithUrl(new Uri(PublicOrigin + HubSetup.HubPath), options =>
        {
            options.Transports = HttpTransportType.WebSockets;
            options.HttpMessageHandlerFactory = _ => Server.CreateHandler();
            options.Headers["Cookie"] = cookie;
            options.Headers["Origin"] = PublicOrigin;
            options.WebSocketFactory = async (context, cancellationToken) =>
            {
                var client = Server.CreateWebSocketClient();
                client.ConfigureRequest = request =>
                {
                    request.Headers["Cookie"] = cookie;
                    request.Headers["Origin"] = PublicOrigin;
                };
                return await client.ConnectAsync(context.Uri, cancellationToken);
            };
        })
        .Build();

    public static async Task<MeBody> GetMeAsync(HttpClient browser) =>
        (await browser.GetFromJsonAsync<MeBody>("/api/me"))!;

    public sealed record MeBody(string Id, string Name, string AvatarUrl, long? Balance, bool CasinoEnabled, DailyInfo? Daily);
}
