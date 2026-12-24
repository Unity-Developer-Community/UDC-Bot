using Discord.Net;
using DiscordBot.Settings;

namespace DiscordBot.Services;

/// <summary>Whether the bot has a privileged intent, and if not, why.</summary>
public enum IntentState
{
    On,
    OffInSettings,
    RefusedByDiscord,
}

/// <summary>
/// The privileged intents this run of the bot has. Services check it before they rely on message content or member
/// events: without the intent Discord sends empty fields, which look the same as a message without text.
/// </summary>
public sealed record GatewayAccess(IntentState MessageContentState, IntentState GuildMembersState)
{
    /// <summary>Gateway close code for an intent the app isn't allowed to use. Discord.Net stops reconnecting after it.</summary>
    public const int DisallowedIntentsCloseCode = 4014;

    private const ApplicationFlags MessageContentFlags = ApplicationFlags.GatewayMessageContent | ApplicationFlags.GatewayMessageContentLimited;
    private const ApplicationFlags GuildMembersFlags = ApplicationFlags.GatewayGuildMembers | ApplicationFlags.GatewayGuildMembersLimited;

    private const GatewayIntents BaseIntents =
        GatewayIntents.Guilds
        | GatewayIntents.GuildMessages
        | GatewayIntents.GuildMessageReactions
        | GatewayIntents.DirectMessages
        | GatewayIntents.GuildVoiceStates;

    /// <summary>Text, embeds and attachments of messages. Always sent for DMs and for messages that mention the bot.</summary>
    public bool MessageContent => MessageContentState == IntentState.On;

    /// <summary>The full member list, and join, leave and update events.</summary>
    public bool GuildMembers => GuildMembersState == IntentState.On;

    public bool AnyPrivileged => MessageContent || GuildMembers;

    public GatewayIntents Intents =>
        BaseIntents
        | (MessageContent ? GatewayIntents.MessageContent : GatewayIntents.None)
        | (GuildMembers ? GatewayIntents.GuildMembers : GatewayIntents.None);

    public static GatewayAccess From(PrivilegedIntentSettings settings) =>
        new(settings.MessageContent ? IntentState.On : IntentState.OffInSettings,
            settings.GuildMembers ? IntentState.On : IntentState.OffInSettings);

    /// <summary>
    /// What to ask for after Discord refused the connection: drops the intents that <paramref name="flags"/> doesn't
    /// grant, or every privileged intent when the flags are unknown (null) or don't explain the refusal.
    /// </summary>
    public GatewayAccess AfterRefusal(ApplicationFlags? flags)
    {
        var dropContent = MessageContent && (flags is not { } f1 || (f1 & MessageContentFlags) == 0);
        var dropMembers = GuildMembers && (flags is not { } f2 || (f2 & GuildMembersFlags) == 0);
        if (!dropContent && !dropMembers)
            dropContent = dropMembers = true;

        return new GatewayAccess(
            dropContent && MessageContent ? IntentState.RefusedByDiscord : MessageContentState,
            dropMembers && GuildMembers ? IntentState.RefusedByDiscord : GuildMembersState);
    }

    /// <summary>True when the disconnect <paramref name="exception"/> says Discord refused an intent.</summary>
    public static bool IsIntentRefusal(Exception? exception)
    {
        for (var e = exception; e != null; e = e.InnerException)
        {
            if (e is WebSocketClosedException { CloseCode: DisallowedIntentsCloseCode })
                return true;
        }
        return false;
    }

    /// <summary>One line per missing intent for the startup report: why it is off and what doesn't work without it.</summary>
    public IReadOnlyList<string> MissingIntentLines()
    {
        var lines = new List<string>();
        if (!MessageContent)
            lines.Add($"Message Content is off ({Reason(MessageContentState, nameof(PrivilegedIntentSettings.MessageContent))}). " +
                      "Not running: edit cards, image spam guard, karma from thanks, code reminders, @everyone scold, help-thread babysitter, recruitment. " +
                      "Delete cards have no text. Text commands only work when the message starts with a mention of the bot.");
        if (!GuildMembers)
            lines.Add($"Server Members is off ({Reason(GuildMembersState, nameof(PrivilegedIntentSettings.GuildMembers))}). " +
                      "Not running: member log, welcome messages. Members who haven't been active since the bot started may show as unknown.");
        return lines;
    }

    private static string Reason(IntentState state, string setting) => state == IntentState.OffInSettings
        ? $"`PrivilegedIntents.{setting}` is false in the settings"
        : "Discord refused it: check the Privileged Gateway Intents in the Developer Portal";
}
