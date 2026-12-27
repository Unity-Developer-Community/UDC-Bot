using System.Diagnostics;
using Discord.Commands;
using Discord.Interactions;
using Discord.WebSocket;
using DiscordBot.Services;
using DiscordBot.Services.Moderation;
using DiscordBot.Settings;
using DiscordBot.Utils;
using Microsoft.Extensions.DependencyInjection;
using RunMode = Discord.Commands.RunMode;

namespace DiscordBot;

public class Program
{
    private int _isInitialized = 0;

    private static Rules _rules = null!;
    private static BotSettings _settings = null!;
    private static UserSettings _userSettings = null!;
    private DiscordSocketClient _client = null!;
    private GatewayAccess _gatewayAccess = null!;

    private CommandService _commandService = null!;
    private InteractionService _interactionService = null!;
    private IServiceProvider _services = null!;

    private readonly CancellationTokenSource _cts = new();

    public static void Main(string[] args) =>
        new Program().MainAsync().GetAwaiter().GetResult();

    private async Task MainAsync()
    {
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; _cts.Cancel(); };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => _cts.Cancel();

        DeserializeSettings();

        await ConnectAsync(GatewayAccess.From(_settings.PrivilegedIntents));

        try
        {
            await Task.Delay(Timeout.Infinite, _cts.Token);
        }
        catch (TaskCanceledException) { }

        LoggingService.LogToConsole("Shutdown signal received, stopping...", ExtendedLogSeverity.Warning);
        using var shutdownTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try { await _client.StopAsync().WaitAsync(shutdownTimeout.Token); }
        catch (OperationCanceledException) { LoggingService.LogToConsole("Client stop timed out.", ExtendedLogSeverity.Warning); }
        LoggingService.LogToConsole("Bot stopped.", ExtendedLogSeverity.Positive);
    }

    private async Task ConnectAsync(GatewayAccess access)
    {
        _gatewayAccess = access;
        var client = new DiscordSocketClient(new DiscordSocketConfig
        {
            // Verbose logs the address of every request, and those hold member IDs.
            LogLevel = LogSeverity.Info,
            AlwaysDownloadUsers = access.GuildMembers,
            MessageCacheSize = 1024,
            GatewayIntents = access.Intents,
        });
        _client = client;
        client.Log += LoggingService.DiscordNetLogger;
        client.Ready += OnReady;
        client.Disconnected += exception =>
        {
            // Not awaited: the new connection must not run inside the old client's event.
            if (GatewayAccess.IsIntentRefusal(exception))
                HandleIntentRefusal(client, access).SafeFireAndForget(nameof(HandleIntentRefusal));
            return Task.CompletedTask;
        };

        await client.LoginAsync(TokenType.Bot, _settings.Token);
        await client.StartAsync();
    }

    /// <summary>
    /// Discord closed the connection because of an intent, and Discord.Net won't reconnect. Before the services exist,
    /// connect again without the refused intents. Later they are already wired to this client, so exit instead: the
    /// container restarts and goes through the first case.
    /// </summary>
    private async Task HandleIntentRefusal(DiscordSocketClient client, GatewayAccess access)
    {
        if (Volatile.Read(ref _isInitialized) != 0 || !access.AnyPrivileged)
        {
            LoggingService.LogToConsole("Discord closed the connection because of a privileged intent (close code 4014). Exiting so the bot can restart without it.",
                ExtendedLogSeverity.Critical);
            Environment.ExitCode = 1;
            _cts.Cancel();
            return;
        }

        try
        {
            ApplicationFlags? flags = null;
            try { flags = (await client.GetApplicationInfoAsync()).Flags; }
            catch (Exception e) { LoggingService.LogToConsole($"Couldn't read which intents the app has: {e.Message}", ExtendedLogSeverity.Warning); }

            var reduced = access.AfterRefusal(flags);
            LoggingService.LogToConsole("Discord refused a privileged intent (close code 4014). Connecting again without it.", ExtendedLogSeverity.Critical);
            foreach (var line in reduced.MissingIntentLines())
                LoggingService.LogToConsole(line, ExtendedLogSeverity.Warning);

            await client.DisposeAsync();
            await ConnectAsync(reduced);
        }
        catch (Exception e)
        {
            LoggingService.LogToConsole($"Couldn't connect without the refused intents, exiting: {e}", ExtendedLogSeverity.Critical);
            Environment.ExitCode = 1;
            _cts.Cancel();
        }
    }

    private Task OnReady()
    {
        // Ready can be called additional times if the bot disconnects for long enough,
        // so we need to make sure we only initialize commands and such for the bot once if it manages to re-establish connection
        if (Interlocked.CompareExchange(ref _isInitialized, 1, 0) != 0) return Task.CompletedTask;

        // Slash command option autocomplete relies on EnableAutocompleteHandlers, which defaults to
        // true. It is set explicitly so a library default change cannot silently disable it.
        _interactionService = new InteractionService(_client, new InteractionServiceConfig
        {
            EnableAutocompleteHandlers = true
        });
        _commandService = new CommandService(new CommandServiceConfig
        {
            CaseSensitiveCommands = false,
            DefaultRunMode = RunMode.Async
        });
        // With RunMode.Async, command exceptions are reported only through this event.
        _commandService.Log += LoggingService.CommandLogger;
        _interactionService.Log += LoggingService.CommandLogger;

        _services = ConfigureServices();

        // Collects the bot-announcement lines logged while starting into one message, which announces the start.
        var startupReport = _services.GetRequiredService<StartupReport>();
        startupReport.Begin(new DateTimeOffset(Process.GetCurrentProcess().StartTime), DateTimeOffset.UtcNow);

        _services.GetRequiredService<CommandHandlingService>();

        // Log bot started to track issues a bit easier
        var logger = _services.GetRequiredService<ILoggingService>();
        logger.Log(LogBehaviour.File, "Bot Started.", ExtendedLogSeverity.Positive);
        logger.LogAction($"[Settings] {_settings.FeatureSummary()}");
        foreach (var line in _gatewayAccess.MissingIntentLines())
            logger.LogAction($"[Intents] {line}", ExtendedLogSeverity.Warning);

        LoggingService.LogToConsole("Bot is connected.", ExtendedLogSeverity.Positive);

        _services.GetRequiredService<BirthdayAnnouncementService>();
        _services.GetRequiredService<AuditLogService>();
        _services.GetRequiredService<MemberLogService>();
        _services.GetRequiredService<ImageSpamGuardService>();
        _services.GetRequiredService<WelcomeService>();
        _services.GetRequiredService<IntroductionWatcherService>();
        _services.GetRequiredService<XpService>();
        _services.GetRequiredService<KarmaService>();
        _services.GetRequiredService<KarmaResetService>();
        _services.GetRequiredService<MemoryLogService>();
        _services.GetRequiredService<LogRetentionService>();
        _services.GetRequiredService<MemberRetentionService>();
        _services.GetRequiredService<TemporaryChannelService>();
        _services.GetRequiredService<UpdateService>();

        // The first slots render loads the art and builds the palette (about 2.7 s): do it now, not on a player's first spin.
        if (_settings.Casino.Enabled)
        {
            WarmUpSlots(_services.GetRequiredService<SlotsRenderer>(), startupReport.BeginStep("Slots art")).SafeFireAndForget(nameof(SlotsRenderer));
        }

        startupReport.MarkEagerServicesResolved();
        return Task.CompletedTask;
    }

    private static async Task WarmUpSlots(SlotsRenderer renderer, IDisposable startupStep)
    {
        using (startupStep)
            await renderer.WarmUpAsync();
    }

    private IServiceProvider ConfigureServices() =>
        new ServiceCollection()
            .AddHttpClient()
            .AddSingleton<IWebClient, Utils.WebClient>()
            .AddSingleton(_cts)
            .AddSingleton(_settings)
            .AddSingleton(_rules)
            .AddSingleton(_userSettings)
            .AddSingleton(_client)
            .AddSingleton(_gatewayAccess)
            .AddSingleton(_commandService)
            .AddSingleton(_interactionService)
            .AddSingleton<CommandHandlingService>()
            .AddSingleton<LogChannels>()
            .AddSingleton<StartupReport>()
            .AddSingleton<LogFiles>()
            .AddSingleton<ILoggingService, LoggingService>()
            .AddSingleton<DatabaseService>()
            .AddSingleton<ICasinoDatabase>(sp => sp.GetRequiredService<DatabaseService>())
            .AddSingleton<WelcomeService>()
            .AddSingleton<IntroductionWatcherService>()
            .AddSingleton<XpService>()
            .AddSingleton<KarmaService>()
            .AddSingleton<ServerService>()
            .AddSingleton<DuelService>()
            .AddSingleton<ProfileCardService>()
            .AddSingleton<AuditLogService>()
            .AddSingleton<MemberLogService>()
            .AddSingleton<BotDeletionRegistry>()
            .AddSingleton<ImageSpamAlertService>()
            .AddSingleton<ImageSpamGuardService>()
            .AddSingleton<EmbedParsingService>()
            .AddSingleton<FeedService>()
            .AddSingleton<UpdateService>()
            .AddSingleton<SearchService>()
            .AddSingleton<CurrencyService>()
            .AddSingleton<ReminderService>()
            .AddSingleton<QuoteService>()
            .AddSingleton<TicketService>()
            .AddSingleton<WeatherService>()
            .AddSingleton<AirportService>()
            .AddSingleton<TipService>()
            .AddSingleton<CannedResponseService>()
            .AddSingleton<UserExtendedService>()
            .AddSingleton<BirthdayAnnouncementService>()
            .AddSingleton<BadgeService>()
            .AddSingleton<CasinoService>()
            .AddSingleton<TransactionFormatter>()
            .AddSingleton<GameService>()
            .AddSingleton<SlotsRenderer>()
            .AddSingleton<SlotsService>()
            .AddSingleton<KarmaResetService>()
            .AddSingleton<MemoryLogService>()
            .AddSingleton<LogRetentionService>()
            .AddSingleton<IMemberDataStore>(sp => sp.GetRequiredService<ReminderService>())
            .AddSingleton<IMemberDataStore>(sp => sp.GetRequiredService<UserExtendedService>())
            .AddSingleton<PrivacyService>()
            .AddSingleton<MemberRetentionService>()
            .AddSingleton<TemporaryChannelService>()
            .BuildServiceProvider();

    private static void DeserializeSettings()
    {
        _settings = SerializeUtil.DeserializeFile<BotSettings>(@"Settings/Settings.json");
        _rules = SerializeUtil.DeserializeFile<Rules>(@"Settings/Rules.json");
        _userSettings = SerializeUtil.DeserializeFile<UserSettings>(@"Settings/UserSettings.json");

        var (errors, warnings) = _settings.Validate();
        warnings.AddRange(_userSettings.Validate());
        foreach (var warning in warnings)
            Console.WriteLine($"[Settings Warning] {warning}");
        if (errors.Count > 0)
        {
            foreach (var error in errors)
                Console.Error.WriteLine($"[Settings Error] {error}");
            throw new InvalidOperationException(
                $"Bot settings validation failed with {errors.Count} error(s). See output above.");
        }
    }
}
