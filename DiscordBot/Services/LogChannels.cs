using System.Diagnostics.CodeAnalysis;
using Discord.WebSocket;
using DiscordBot.Settings;

namespace DiscordBot.Services.Logging;

/// <summary>What a log message is about, which picks the channel it goes to.</summary>
public enum LogTopic
{
    /// <summary>Everything else: always <c>BotAnnouncement</c>.</summary>
    General,
    /// <summary>Message edits, deletes, bulk deletes and thread deletes (<c>Channels.MessageAudit</c>).</summary>
    MessageAudit,
    /// <summary>Joins, leaves and name changes (<c>Channels.MemberLog</c>).</summary>
    MemberLog,
    /// <summary>The startup report (<c>Channels.Startup</c>).</summary>
    Startup,
    /// <summary>Moderation reports such as image spam (<c>Channels.ModerationLog</c>).</summary>
    Moderation,
}

/// <summary>
/// Picks the channel for a <see cref="LogTopic"/>: the topic's optional channel when it is set and found,
/// otherwise <c>BotAnnouncement</c>. Channels are looked up on each call because the cache may not be ready
/// when a service is created.
/// </summary>
public sealed class LogChannels(DiscordSocketClient client, BotSettings settings)
{
    private readonly ChannelSettings _channels = settings.Channels;

    /// <summary>The channel for <paramref name="topic"/>, or null when neither it nor <c>BotAnnouncement</c> is available.</summary>
    public IMessageChannel? Resolve(LogTopic topic)
    {
        var id = ResolveId(_channels, topic, channelId => client.GetChannel(channelId) is IMessageChannel);
        return id != 0 ? client.GetChannel(id) as IMessageChannel : null;
    }

    /// <summary>True for <c>BotAnnouncement</c> and every configured topic channel: the bot's own log channels, whose messages are never logged.</summary>
    public bool IsLogChannel(ulong channelId) => IsLogChannel(_channels, channelId);

    /// <summary>
    /// True for a complaint ticket (<c>!complain</c>), open or closed, and for threads in one: members are told these
    /// stay between them and the moderators, so nothing from them is logged.
    /// </summary>
    public bool IsComplaintChannel(IChannel? channel) => IsComplaintChannel(_channels, channel, client.GetChannel);

    /// <summary>
    /// True when <c>@everyone</c> can see the channel, which is all the message audit and the image spam alert may copy.
    /// A thread follows its parent and a private thread never counts. Nor does a channel or parent that isn't found, or a
    /// complaint ticket, whatever its permissions say.
    /// </summary>
    public bool IsPublicChannel([NotNullWhen(true)] IChannel? channel) => IsPublicChannel(_channels, channel, client.GetChannel);

    /// <summary>The channels whose old bot messages are deleted, each once: the log channels and the AutoMod channel, which gets the image spam alerts.</summary>
    internal static IReadOnlyList<(string Name, ulong Id)> SweptChannels(ChannelSettings channels) =>
        new (string Name, ulong Id)[]
        {
            (nameof(channels.BotAnnouncement), channels.BotAnnouncement?.Id ?? 0),
            (nameof(channels.MemberLog), channels.MemberLog?.Id ?? 0),
            (nameof(channels.MessageAudit), channels.MessageAudit?.Id ?? 0),
            (nameof(channels.Startup), channels.Startup?.Id ?? 0),
            (nameof(channels.ModerationLog), channels.ModerationLog?.Id ?? 0),
            (nameof(channels.AutoMod), channels.AutoMod?.Id ?? 0),
        }.Where(c => c.Id != 0).DistinctBy(c => c.Id).ToList();

    internal static bool IsComplaintChannel(ChannelSettings channels, IChannel? channel, Func<ulong, IChannel?> getChannel)
    {
        // Discord gives a thread's parent channel as its category. The thread's own name doesn't count: anyone can pick it.
        if (channel is IThreadChannel thread)
            channel = thread.CategoryId is { } parentId ? getChannel(parentId) : null;
        if (channel is not IGuildChannel)
            return false;

        if (channel is INestedChannel { CategoryId: { } categoryId } && categoryId != 0
            && (categoryId == channels.ComplaintCategoryId || categoryId == channels.ClosedComplaintCategoryId))
            return true;
        return HasPrefix(channel.Name, channels.ComplaintPrefix) || HasPrefix(channel.Name, channels.ClosedComplaintPrefix);
    }

    internal static bool IsPublicChannel(ChannelSettings channels, [NotNullWhen(true)] IChannel? channel, Func<ulong, IChannel?> getChannel)
    {
        if (channel == null || IsComplaintChannel(channels, channel, getChannel))
            return false;
        if (channel is IThreadChannel thread)
        {
            if (thread.Type == ThreadType.PrivateThread)
                return false;
            // Discord gives a thread's parent channel as its category.
            channel = thread.CategoryId is { } parentId ? getChannel(parentId) : null;
        }
        if (channel is not IGuildChannel guildChannel)
            return false;

        // Discord copies a category's permissions into its channels, so the channel's own decide.
        var everyone = guildChannel.Guild.EveryoneRole;
        var overwrite = guildChannel.GetPermissionOverwrite(everyone);
        if (!Allows(overwrite?.ViewChannel, everyone.Permissions.ViewChannel))
            return false;
        // The chat of a voice or stage channel is only there for those who may connect to it.
        return guildChannel is not IVoiceChannel || Allows(overwrite?.Connect, everyone.Permissions.Connect);
    }

    private static bool Allows(PermValue? overwrite, bool byRole) => overwrite switch
    {
        PermValue.Allow => true,
        PermValue.Deny => false,
        _ => byRole,
    };

    // The ticket channels get the prefix in Discord's form: lowercase, with dashes for spaces.
    private static bool HasPrefix(string name, string? prefix) =>
        !string.IsNullOrWhiteSpace(prefix) && name.StartsWith(prefix.Replace(' ', '-'), StringComparison.OrdinalIgnoreCase);

    /// <summary>The configured ID for <paramref name="topic"/> when <paramref name="exists"/> finds it, else the <c>BotAnnouncement</c> ID, else 0.</summary>
    internal static ulong ResolveId(ChannelSettings channels, LogTopic topic, Func<ulong, bool> exists)
    {
        var topicId = TopicId(channels, topic);
        if (topicId != 0 && exists(topicId))
            return topicId;
        return channels.BotAnnouncement?.Id ?? 0;
    }

    internal static bool IsLogChannel(ChannelSettings channels, ulong channelId)
    {
        if (channelId == 0)
            return false;
        return channelId == channels.BotAnnouncement?.Id
            || channelId == channels.MemberLog?.Id
            || channelId == channels.MessageAudit?.Id
            || channelId == channels.Startup?.Id
            || channelId == channels.ModerationLog?.Id;
    }

    private static ulong TopicId(ChannelSettings channels, LogTopic topic) => topic switch
    {
        LogTopic.MessageAudit => channels.MessageAudit?.Id ?? 0,
        LogTopic.MemberLog => channels.MemberLog?.Id ?? 0,
        LogTopic.Startup => channels.Startup?.Id ?? 0,
        LogTopic.Moderation => channels.ModerationLog?.Id ?? 0,
        _ => 0,
    };
}
