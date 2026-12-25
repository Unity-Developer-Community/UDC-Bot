namespace DiscordBot.Settings;

public class BotSettings
{
    public string Token { get; set; } = string.Empty;
    public string Invite { get; set; } = string.Empty;
    public string DbConnectionString { get; set; } = string.Empty;
    public string ServerRootPath { get; set; } = string.Empty;
    public string AssetsRootPath { get; set; } = "./Assets";
    public char Prefix { get; set; }
    public ulong GuildId { get; set; }
    public int WelcomeMessageDelaySeconds { get; set; } = 300;
    public string WikipediaSearchPage { get; set; } = string.Empty;

    public PrivilegedIntentSettings PrivilegedIntents { get; set; } = new();
    public ChannelSettings Channels { get; set; } = new();
    public RoleSettings Roles { get; set; } = new();
    public UnityHelpSettings UnityHelp { get; set; } = new();
    public CasinoSettings Casino { get; set; } = new();
    public BirthdaySettings Birthday { get; set; } = new();
    public IntroductionWatchSettings IntroductionWatch { get; set; } = new();
    public ApiKeySettings ApiKeys { get; set; } = new();
    public FunCommandSettings FunCommands { get; set; } = new();
    public ImageSpamGuardSettings ImageSpamGuard { get; set; } = new();
    public MemberLogSettings MemberLog { get; set; } = new();
    public UnityNewsSettings UnityNews { get; set; } = new();
    public AuditLogSettings AuditLog { get; set; } = new();
    public LogRetentionSettings LogRetention { get; set; } = new();
    public MemberDataRetentionSettings MemberDataRetention { get; set; } = new();

    /// <summary>For the startup report: <c>On: casino, birthdays. Off: introduction watch.</c></summary>
    public string FeatureSummary()
    {
        var features = new (string Name, bool On)[]
        {
            ("casino", Casino.Enabled),
            ("birthdays", Birthday.Enabled),
            ("image spam guard", ImageSpamGuard.Enabled),
            ("introduction watch", IntroductionWatch.Enabled),
            (LogRetention.DryRun ? "log channel clean-up (dry run)" : "log channel clean-up", LogRetention.Enabled),
            (MemberDataRetention.DryRun ? "member data clean-up (dry run)" : "member data clean-up", MemberDataRetention.Enabled),
            ("username cards", MemberLog.UsernameChanges),
            ("display-name cards", MemberLog.DisplayNameChanges),
            ("blog discussion cards", UnityNews.BlogDiscussionCard),
        };
        static string List(IEnumerable<string> names) => names.Any() ? string.Join(", ", names) : "none";
        return $"On: {List(features.Where(f => f.On).Select(f => f.Name))}. Off: {List(features.Where(f => !f.On).Select(f => f.Name))}.";
    }

    public (List<string> Errors, List<string> Warnings) Validate()
    {
        var errors = new List<string>();
        var warnings = new List<string>();

        if (string.IsNullOrWhiteSpace(Token))
            errors.Add("Token is not configured — bot cannot authenticate");
        if (GuildId == 0)
            errors.Add("GuildId is not configured");
        if (Prefix == '\0')
            errors.Add("Prefix is not configured");
        if (string.IsNullOrWhiteSpace(DbConnectionString))
            errors.Add("DbConnectionString is not configured — database features will fail");

        if (string.IsNullOrWhiteSpace(ServerRootPath))
            warnings.Add("ServerRootPath is empty — runtime data storage may fail");

        ValidateChannel(warnings, Channels.General, nameof(Channels.General));
        ValidateChannel(warnings, Channels.Introduction, nameof(Channels.Introduction));
        ValidateChannel(warnings, Channels.BotAnnouncement, nameof(Channels.BotAnnouncement));
        ValidateChannel(warnings, Channels.BotCommands, nameof(Channels.BotCommands));
        ValidateChannel(warnings, Channels.UnityNews, nameof(Channels.UnityNews));
        ValidateChannel(warnings, Channels.UnityReleases, nameof(Channels.UnityReleases));
        ValidateChannel(warnings, Channels.Rules, nameof(Channels.Rules));

        if (Birthday.Enabled)
            ValidateChannel(warnings, Channels.BirthdayAnnouncement, nameof(Channels.BirthdayAnnouncement));

        if (UnityNews.BlogDiscussionCard && (Channels.UnityDiscussion is null || Channels.UnityDiscussion.Id == 0))
            warnings.Add("UnityDiscussion is not configured; blog discussion cards are skipped");

        if (IntroductionWatch.Enabled && IntroductionWatch.DelayMinutes < 1)
            warnings.Add("IntroductionWatch.DelayMinutes is less than 1 — 1 minute will be used");

        if (Casino.Enabled && Casino.StartingTokens < 0)
            errors.Add("Casino.StartingTokens is negative");
        if (Casino.Enabled && Casino.GiftMinAccountAgeDays < 0)
            errors.Add("Casino.GiftMinAccountAgeDays is negative (use 0 to turn the limit off)");

        if (ImageSpamGuard.Enabled)
        {
            ValidateChannel(warnings, Channels.AutoMod, nameof(Channels.AutoMod));
            ValidateSpamRule(warnings, ImageSpamGuard.SingleImage, nameof(ImageSpamGuard.SingleImage));
            ValidateSpamRule(warnings, ImageSpamGuard.FourImages, nameof(ImageSpamGuard.FourImages));
            ValidateSpamRule(warnings, ImageSpamGuard.OtherCount, nameof(ImageSpamGuard.OtherCount));
            ValidateSpamRule(warnings, ImageSpamGuard.Mixed, nameof(ImageSpamGuard.Mixed));
            if (ImageSpamGuard.WindowMinutes < 1)
                warnings.Add("ImageSpamGuard.WindowMinutes must be at least 1");
            if (ImageSpamGuard.TimeoutHours is < 1 or > ImageSpamGuardSettings.MaxTimeoutHours)
                warnings.Add($"ImageSpamGuard.TimeoutHours must be between 1 and {ImageSpamGuardSettings.MaxTimeoutHours} (Discord's 28-day limit)");
            if (ImageSpamGuard.EditedImages is { Enabled: true, QuickEditSeconds: < 0 })
                warnings.Add("ImageSpamGuard.EditedImages.QuickEditSeconds is negative; the quick-edit trigger is off (use 0 to turn it off)");
            if (ImageSpamGuard.EditedImages is { Enabled: true, MaxOriginalTextLength: < 0 })
                warnings.Add("ImageSpamGuard.EditedImages.MaxOriginalTextLength is negative; no message counts as short");
            if (ImageSpamGuard.VoiceChannels is { Enabled: true, QuietMinutes: < 1 })
                warnings.Add("ImageSpamGuard.VoiceChannels.QuietMinutes must be at least 1");
            if (ImageSpamGuard.VoiceChannels is { Enabled: true, ConnectedQuickEditSeconds: < 0 })
                warnings.Add("ImageSpamGuard.VoiceChannels.ConnectedQuickEditSeconds is negative; the connected quick-edit trigger is off (use 0 to turn it off)");
        }

        if (AuditLog.EffectiveCommandCleanupBots.Any(bot => string.IsNullOrWhiteSpace(bot.Prefix) || bot.BotId == 0))
            warnings.Add("AuditLog.CommandCleanupBots has an entry without a Prefix or BotId; it is ignored");

        // The log files use Days whether or not the channel sweep is on.
        if (LogRetention.Days < 1)
            errors.Add("LogRetention.Days must be at least 1");
        else if (LogRetention.Days > LogRetentionSettings.PublishedDays)
            warnings.Add($"LogRetention.Days is above {LogRetentionSettings.PublishedDays}, the period the privacy policy promises");
        if (LogRetention is { Enabled: true, MaxDeletesPerRun: < 1 })
            errors.Add("LogRetention.MaxDeletesPerRun must be at least 1");

        if (MemberDataRetention.Enabled)
        {
            if (MemberDataRetention.DaysAfterLeaving < 1)
                errors.Add("MemberDataRetention.DaysAfterLeaving must be at least 1");
            else if (MemberDataRetention.DaysAfterLeaving > MemberDataRetentionSettings.PublishedDays)
                warnings.Add($"MemberDataRetention.DaysAfterLeaving is above {MemberDataRetentionSettings.PublishedDays}, the period the privacy policy promises");
            if (MemberDataRetention.MaxChecksPerRun < 1)
                errors.Add("MemberDataRetention.MaxChecksPerRun must be at least 1");
        }

        return (errors, warnings);
    }

    private static void ValidateSpamRule(List<string> warnings, ImageSpamRuleSettings? rule, string name)
    {
        if (rule is { Enabled: true, Channels: < 1 })
            warnings.Add($"ImageSpamGuard.{name}.Channels must be at least 1 — the rule will not act until it is fixed");
    }

    private static void ValidateChannel(List<string> warnings, ChannelInfo? channel, string name)
    {
        if (channel is null || channel.Id == 0)
            warnings.Add($"{name} is not configured (null or Id=0)");
    }
}

/// <summary>
/// Which of Discord's privileged intents the bot asks for. Turn one off when Discord has removed the app's access to it.
/// What stops working without each is in <see cref="Services.GatewayAccess.MissingIntentLines"/>.
/// </summary>
public class PrivilegedIntentSettings
{
    public bool MessageContent { get; set; } = true;
    public bool GuildMembers { get; set; } = true;
}

public class ChannelSettings
{
    public ChannelInfo Introduction { get; set; } = null!;
    public ChannelInfo General { get; set; } = null!;
    public ChannelInfo GenericHelp { get; set; } = null!;
    public ChannelInfo BotAnnouncement { get; set; } = null!;
    public ChannelInfo BotCommands { get; set; } = null!;
    public ChannelInfo UnityNews { get; set; } = null!;
    public ChannelInfo UnityReleases { get; set; } = null!;
    public ChannelInfo Rules { get; set; } = null!;
    public ChannelInfo BirthdayAnnouncement { get; set; } = null!;
    public ChannelInfo AutoMod { get; set; } = null!;

    /// <summary>Optional: join, leave and name-change cards (which name changes: <see cref="MemberLogSettings"/>). Falls back to <see cref="BotAnnouncement"/> when unset.</summary>
    public ChannelInfo? MemberLog { get; set; }

    /// <summary>Optional: message edit, delete, bulk delete and thread delete cards. Falls back to <see cref="BotAnnouncement"/> when unset.</summary>
    public ChannelInfo? MessageAudit { get; set; }

    /// <summary>Optional: the startup report card. Falls back to <see cref="BotAnnouncement"/> when unset.</summary>
    public ChannelInfo? Startup { get; set; }

    /// <summary>Optional: the full image spam report. Falls back to <see cref="BotAnnouncement"/> when unset.</summary>
    public ChannelInfo? ModerationLog { get; set; }

    /// <summary>Optional: a short card of each blog post, with a link to its forum post. Needs <see cref="UnityNewsSettings.BlogDiscussionCard"/>.</summary>
    public ChannelInfo? UnityDiscussion { get; set; }

    public ulong ComplaintCategoryId { get; set; }
    public string ComplaintPrefix { get; set; } = string.Empty;
    public ulong ClosedComplaintCategoryId { get; set; }
    public string ClosedComplaintPrefix { get; set; } = string.Empty;
}

public class RoleSettings
{
    public ulong SubsReleases { get; set; }
    public ulong SubsNews { get; set; }
    public ulong Moderator { get; set; }
    public ulong TipsUser { get; set; }
}

public class UnityHelpSettings
{
    public string TipImageDirectory { get; set; } = string.Empty;
    public int TipMaxImageFileSize { get; set; } = 1024 * 1024 * 10;
    public int TipMaxDirectoryFileSize { get; set; } = 1024 * 1024 * 1024;
}

public class CasinoSettings
{
    public bool Enabled { get; set; } = true;
    public long StartingTokens { get; set; } = 1000;
    public List<ulong> AllowedChannels { get; set; } = new();
    public int GameTimeoutMinutes { get; set; } = 5;
    public long DailyRewardTokens { get; set; } = 100;
    public int DailyRewardIntervalSeconds { get; set; } = 86400;
    /// <summary>How old a casino account must be before it can gift tokens. 0 turns the limit off.</summary>
    public int GiftMinAccountAgeDays { get; set; } = 30;
}

public class BirthdaySettings
{
    public bool Enabled { get; set; } = true;
    public int CheckIntervalMinutes { get; set; } = 240;
}

public class IntroductionWatchSettings
{
    public bool Enabled { get; set; } = false;
    public int DelayMinutes { get; set; } = 5;
}

public class ApiKeySettings
{
    public string Weather { get; set; } = string.Empty;
    public string Flight { get; set; } = string.Empty;
    public string FlightSecret { get; set; } = string.Empty;
    public string AirLab { get; set; } = string.Empty;
}

public class FunCommandSettings
{
    public string? SlapObjectsTable { get; set; } = null;
    public List<string> SlapChoices { get; set; } = [];
    public List<string> SlapFails { get; set; } = [];
}

public class ImageSpamGuardSettings
{
    /// <summary>Discord timeouts can't be longer than 28 days.</summary>
    public const int MaxTimeoutHours = 28 * 24;

    /// <summary>Turns the whole guard on or off. Each rule below can also be turned off on its own.</summary>
    public bool Enabled { get; set; } = false;
    // A message counts when all its attachments are images (at least one). Each rule counts the distinct channels
    // of a member's counted messages within the window; several messages in one channel count once.
    /// <summary>Messages with exactly one image.</summary>
    public ImageSpamRuleSettings SingleImage { get; set; } = new() { Channels = 4 };
    /// <summary>Messages with exactly four images, the usual scam shape.</summary>
    public ImageSpamRuleSettings FourImages { get; set; } = new() { Channels = 2 };
    /// <summary>Messages with any other exact image count (2, 3, 5, …), each count on its own.</summary>
    public ImageSpamRuleSettings OtherCount { get; set; } = new() { Channels = 3 };
    /// <summary>Messages with any image count together.</summary>
    public ImageSpamRuleSettings Mixed { get; set; } = new() { Channels = 6 };
    /// <summary>The rules count messages within this window.</summary>
    public int WindowMinutes { get; set; } = 15;
    public int TimeoutHours { get; set; } = 24;
    /// <summary>Images added to a message by editing it (scammers post a short message, then edit the images in).</summary>
    public ImageSpamEditSettings EditedImages { get; set; } = new();
    /// <summary>Images in the text chat of a voice or stage channel, where scam accounts post when nobody is around.</summary>
    public ImageSpamVoiceSettings VoiceChannels { get; set; } = new();
}

/// <summary>
/// Rules for the text chat of voice and stage channels. An image post or an image edit triggers at once when no human is
/// connected and nobody else has talked there recently; a quick image edit triggers at once (see <see cref="ConnectedQuickEditSeconds"/>).
/// Edits are only seen while <see cref="ImageSpamEditSettings.Enabled"/> is on.
/// </summary>
public class ImageSpamVoiceSettings
{
    /// <summary>Turns the voice chat rules off. The normal rules still apply to these chats.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>The chat counts as quiet when no other non-bot member posted in it within this many minutes before the message.</summary>
    public int QuietMinutes { get; set; } = 10;
    /// <summary>
    /// With humans connected, images edited into a message within this many seconds of posting it trigger at once.
    /// 0 turns off only this case. Empty chats use <see cref="ImageSpamEditSettings.QuickEditSeconds"/> instead.
    /// </summary>
    public int ConnectedQuickEditSeconds { get; set; } = 10;
}

/// <summary>
/// An edit that adds images counts like a new image post. A quick edit of a short message triggers at once.
/// </summary>
public class ImageSpamEditSettings
{
    /// <summary>Watch edits at all. Off: only new messages are counted.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>
    /// An edit that adds images to a message that had none, within this many seconds of posting it, triggers at once
    /// (when the message was short, see <see cref="MaxOriginalTextLength"/>). 0 turns off only this immediate trigger.
    /// </summary>
    public int QuickEditSeconds { get; set; } = 60;
    /// <summary>The message before the edit had fewer than this many characters (trimmed) to count as short.</summary>
    public int MaxOriginalTextLength { get; set; } = 10;
}

/// <summary>One image spam rule: it triggers once a member's counted messages span <see cref="Channels"/> distinct channels.</summary>
public class ImageSpamRuleSettings
{
    public bool Enabled { get; set; } = true;
    /// <summary>Distinct channels that trigger the rule. Below 1, the rule never acts (with a startup warning).</summary>
    public int Channels { get; set; }
}

/// <summary>Which name-change cards the member log posts. The others are not recorded anywhere.</summary>
public class MemberLogSettings
{
    /// <summary>Username changes. Rare, so worth a card.</summary>
    public bool UsernameChanges { get; set; } = true;
    /// <summary>Global display name and server nickname changes, which people make often.</summary>
    public bool DisplayNameChanges { get; set; } = false;
}

public class AuditLogSettings
{
    /// <summary>
    /// Other bots that delete their own command messages (such as Wick's <c>w!</c>). A deleted message starting with a
    /// prefix gets no "Message deleted" card when the audit log shows that bot deleted it. Null uses <see cref="DefaultCommandCleanupBots"/>.
    /// </summary>
    public List<CommandCleanupBot>? CommandCleanupBots { get; set; }

    public static readonly IReadOnlyList<CommandCleanupBot> DefaultCommandCleanupBots =
        [new CommandCleanupBot { Prefix = "w!", BotId = 536991182035746816 }];

    public IReadOnlyList<CommandCleanupBot> EffectiveCommandCleanupBots => CommandCleanupBots ?? DefaultCommandCleanupBots;
}

/// <summary>
/// How long logs are kept. <see cref="Days"/> always applies to the log files; the other settings are for the hourly sweep that
/// deletes the bot's own messages from its log channels and the AutoMod channel.
/// </summary>
public class LogRetentionSettings
{
    /// <summary>What the privacy policy promises.</summary>
    public const int PublishedDays = 30;

    /// <summary>Turns the channel sweep on.</summary>
    public bool Enabled { get; set; } = false;
    /// <summary>The sweep only counts what it would delete, without a limit, and logs it. Deletions can't be undone.</summary>
    public bool DryRun { get; set; } = true;
    public int Days { get; set; } = PublishedDays;
    /// <summary>Limit per hourly run over all channels; the rest waits for the next run.</summary>
    public int MaxDeletesPerRun { get; set; } = 500;
}

/// <summary>Erases what the bot stores about people who left the server. See <c>MemberRetentionService</c>.</summary>
public class MemberDataRetentionSettings
{
    /// <summary>What the privacy policy promises.</summary>
    public const int PublishedDays = 30;

    /// <summary>Records when people with stored data leave, and runs the daily clean-up.</summary>
    public bool Enabled { get; set; } = false;
    /// <summary>Leave dates are recorded, but the daily run only counts whose data it would erase. Erasing can't be undone.</summary>
    public bool DryRun { get; set; } = true;
    public int DaysAfterLeaving { get; set; } = PublishedDays;
    /// <summary>
    /// Limit per daily run for looking up members one at a time to find who left, which is only needed without a complete
    /// member list, and again for the lookup before each erasure. The rest waits for the next run.
    /// </summary>
    public int MaxChecksPerRun { get; set; } = 5000;
}

public class CommandCleanupBot
{
    public string Prefix { get; set; } = string.Empty;
    public ulong BotId { get; set; }
}

public class UnityNewsSettings
{
    /// <summary>After each blog forum post, a short card in <see cref="ChannelSettings.UnityDiscussion"/>.</summary>
    public bool BlogDiscussionCard { get; set; } = true;

    /// <summary>Which blog posts get a discussion card; every post still goes to the news channel.</summary>
    public BlogDiscussionFilterSettings DiscussionFilter { get; set; } = new();
}

public class BlogDiscussionFilterSettings
{
    /// <summary>Article topics or tags that keep a post out. Null uses <see cref="Domain.UnityNews.BlogDiscussionFilter.DefaultBlockedTopics"/>.</summary>
    public List<string>? BlockedTopics { get; set; }

    /// <summary>Whole words or phrases in the title that keep a post out. Null uses <see cref="Domain.UnityNews.BlogDiscussionFilter.DefaultBlockedTitleWords"/>.</summary>
    public List<string>? BlockedTitleWords { get; set; }

    public IReadOnlyList<string> EffectiveBlockedTopics => BlockedTopics ?? Domain.UnityNews.BlogDiscussionFilter.DefaultBlockedTopics;
    public IReadOnlyList<string> EffectiveBlockedTitleWords => BlockedTitleWords ?? Domain.UnityNews.BlogDiscussionFilter.DefaultBlockedTitleWords;
}

public class ChannelInfo
{
    public string Desc { get; set; } = string.Empty;
    public ulong Id { get; set; }
}
