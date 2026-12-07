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

        _client = new DiscordSocketClient(new DiscordSocketConfig
        {
            LogLevel = LogSeverity.Verbose,
            AlwaysDownloadUsers = true,
            MessageCacheSize = 1024,
            GatewayIntents = GatewayIntents.Guilds
                           | GatewayIntents.GuildMembers
                           | GatewayIntents.GuildMessages
                           | GatewayIntents.GuildMessageReactions
                           | GatewayIntents.DirectMessages
                           | GatewayIntents.MessageContent,
        });
        _client.Log += LoggingService.DiscordNetLogger;

        await _client.LoginAsync(TokenType.Bot, _settings.Token);
        await _client.StartAsync();

        _client.Ready += () =>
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
            _commandService.Log += LoggingService.DiscordNetLogger;

            _services = ConfigureServices();

            // Collects the bot-announcement lines logged while starting into one message, which announces the start.
            var startupReport = _services.GetRequiredService<StartupReport>();
            startupReport.Begin(new DateTimeOffset(Process.GetCurrentProcess().StartTime), DateTimeOffset.UtcNow);

            _services.GetRequiredService<CommandHandlingService>();

            // Log bot started to track issues a bit easier
            var logger = _services.GetRequiredService<ILoggingService>();
            logger.Log(LogBehaviour.File, "Bot Started.", ExtendedLogSeverity.Positive);
            logger.LogAction($"[Settings] {_settings.FeatureSummary()}");

            LoggingService.LogToConsole("Bot is connected.", ExtendedLogSeverity.Positive);

            _services.GetRequiredService<UnityHelpService>();
            _services.GetRequiredService<RecruitService>();
            _services.GetRequiredService<BirthdayAnnouncementService>();
            _services.GetRequiredService<AuditLogService>();
            _services.GetRequiredService<MemberLogService>();
            _services.GetRequiredService<ImageSpamGuardService>();
            _services.GetRequiredService<WelcomeService>();
            _services.GetRequiredService<IntroductionWatcherService>();
            _services.GetRequiredService<XpService>();
            _services.GetRequiredService<KarmaService>();
            _services.GetRequiredService<CodeCheckService>();
            _services.GetRequiredService<EveryoneScoldService>();
            _services.GetRequiredService<MikuService>();
            _services.GetRequiredService<KarmaResetService>();
            _services.GetRequiredService<MemoryLogService>();
            _services.GetRequiredService<CasinoMemberSyncService>();

            // The first slots render loads the art and builds the palette (about 2.7 s): do it now, not on a player's first spin.
            if (_settings.Casino.Enabled)
            {
                WarmUpSlots(_services.GetRequiredService<SlotsRenderer>(), startupReport.BeginStep("Slots art")).SafeFireAndForget(nameof(SlotsRenderer));
            }

            startupReport.MarkEagerServicesResolved();
            return Task.CompletedTask;
        };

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
            .AddSingleton(_commandService)
            .AddSingleton(_interactionService)
            .AddSingleton<CommandHandlingService>()
            .AddSingleton<LogChannels>()
            .AddSingleton<StartupReport>()
            .AddSingleton<ILoggingService, LoggingService>()
            .AddSingleton<DatabaseService>()
            .AddSingleton<ICasinoDatabase>(sp => sp.GetRequiredService<DatabaseService>())
            .AddSingleton<WelcomeService>()
            .AddSingleton<IntroductionWatcherService>()
            .AddSingleton<XpService>()
            .AddSingleton<KarmaService>()
            .AddSingleton<CodeCheckService>()
            .AddSingleton<EveryoneScoldService>()
            .AddSingleton<MikuService>()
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
            .AddSingleton<UnityHelpService>()
            .AddSingleton<RecruitService>()
            .AddSingleton<UpdateService>()
            .AddSingleton<SearchService>()
            .AddSingleton<CurrencyService>()
            .AddSingleton<ReminderService>()
            .AddSingleton<WeatherService>()
            .AddSingleton<AirportService>()
            .AddSingleton<TipService>()
            .AddSingleton<CannedResponseService>()
            .AddSingleton<UserExtendedService>()
            .AddSingleton<BirthdayAnnouncementService>()
            .AddSingleton<BadgeService>()
            .AddSingleton<CasinoService>()
            .AddSingleton<ICasinoMemberSource, GuildCasinoMemberSource>()
            .AddSingleton<CasinoMemberSyncService>()
            .AddSingleton<TransactionFormatter>()
            .AddSingleton<GameService>()
            .AddSingleton<SlotsRenderer>()
            .AddSingleton<SlotsService>()
            .AddSingleton<KarmaResetService>()
            .AddSingleton<MemoryLogService>()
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
