using System.Text.RegularExpressions;
using Discord.WebSocket;

namespace DiscordBot.Services.Server;

public enum QuoteOutcome
{
    Quoted,
    /// <summary>There is no such message, or the member may not read it: the caller can't tell which.</summary>
    Refused,
    /// <summary>The member may read it, but bot messages aren't quoted.</summary>
    BotMessage,
}

/// <summary>
/// Quoting copies a message into another channel, and the bot can read more channels than most members: a member only
/// quotes what they can read themselves, and nothing leaves a complaint ticket.
/// </summary>
public sealed partial class QuoteService(DiscordSocketClient client, LogChannels logChannels)
{
    public const string Refusal = "I couldn't find that message, or you don't have access to it.";

    [GeneratedRegex(@"^<?https://(?:(?:ptb|canary)\.)?discord(?:app)?\.com/channels/(\d+)/(\d+)/(\d+)/?>?$")]
    private static partial Regex MessageLink();

    /// <summary>A message link, or a bare message ID (which leaves the guild and channel null).</summary>
    internal static bool TryParse(string text, out ulong? guildId, out ulong? channelId, out ulong messageId)
    {
        (guildId, channelId) = (null, null);
        text = text.Trim();
        if (ulong.TryParse(text, out messageId))
            return true;

        var match = MessageLink().Match(text);
        if (!match.Success
            || !ulong.TryParse(match.Groups[1].Value, out var guild)
            || !ulong.TryParse(match.Groups[2].Value, out var channel)
            || !ulong.TryParse(match.Groups[3].Value, out messageId))
            return false;

        (guildId, channelId) = (guild, channel);
        return true;
    }

    /// <summary>The channel with this ID, or null when there is none or the bot can't read it.</summary>
    public async Task<IChannel?> FindChannelAsync(ulong channelId)
    {
        try
        {
            return await ((IDiscordClient)client).GetChannelAsync(channelId);
        }
        catch (Discord.Net.HttpException)
        {
            return null;
        }
    }

    /// <summary>
    /// Quotes a message of <paramref name="source"/> for <paramref name="requester"/> into <paramref name="destinationId"/>.
    /// Access is checked before the message is looked for. <paramref name="known"/> is the message when Discord already
    /// sent it with the command.
    /// </summary>
    public async Task<(QuoteOutcome Outcome, IMessage? Message, Embed? Embed)> QuoteAsync(IGuild? guild, IUser requester,
        IChannel? source, ulong destinationId, ulong messageId, IMessage? known = null)
    {
        var refused = (QuoteOutcome.Refused, (IMessage?)null, (Embed?)null);
        if (guild == null || source is not IMessageChannel channel)
            return refused;

        try
        {
            // Fetched, not taken from the cache: without the member intent a cached member's roles can be out of date.
            var restGuild = await client.Rest.GetGuildAsync(guild.Id);
            var member = restGuild == null ? null : await restGuild.GetUserAsync(requester.Id);
            if (member == null || !await CanReadAsync(member, guild.Id, source, destinationId,
                    id => guild.GetChannelAsync(id), IsThreadMemberAsync, logChannels.IsComplaintChannel))
                return refused;

            var message = known ?? await channel.GetMessageAsync(messageId);
            if (message == null)
                return refused;
            if (message.Author.IsBot)
                return (QuoteOutcome.BotMessage, message, null);

            return (QuoteOutcome.Quoted, message, QuoteEmbed(guild.Id, (IGuildChannel)source, message, requester));
        }
        // Nothing could be established, for instance because the bot can't read the channel itself.
        catch (Discord.Net.HttpException)
        {
            return refused;
        }
    }

    private async Task<bool> IsThreadMemberAsync(IThreadChannel thread, ulong userId) =>
        await client.Rest.GetChannelAsync(thread.Id) is Discord.Rest.RestThreadChannel fetched
        && await fetched.GetUserAsync(userId) != null;

    /// <summary>
    /// Whether <paramref name="member"/> may have a message of <paramref name="source"/> copied to
    /// <paramref name="destinationId"/>: they can view the channel and read its history (a thread follows its parent, and
    /// a private one must also be visible to them), and a complaint ticket is only quoted within itself. False whenever
    /// that can't be established.
    /// </summary>
    internal static async Task<bool> CanReadAsync(IGuildUser member, ulong guildId, IChannel source, ulong destinationId,
        Func<ulong, Task<IGuildChannel?>> getChannel, Func<IThreadChannel, ulong, Task<bool>> isThreadMember,
        Func<IChannel, bool> isComplaint)
    {
        if (source is not IGuildChannel channel || channel.GuildId != guildId)
            return false;

        var thread = source as IThreadChannel;
        if (thread != null)
        {
            // Discord gives a thread's parent channel as its category.
            if (thread.CategoryId is not { } parentId || await getChannel(parentId) is not { } parent)
                return false;
            channel = parent;
        }

        if (source.Id != destinationId && isComplaint(channel))
            return false;

        var permissions = member.GetPermissions(channel);
        if (!permissions.ViewChannel || !permissions.ReadMessageHistory)
            return false;
        // The chat of a voice or stage channel is only there for those who may connect to it.
        if (channel is IVoiceChannel && !permissions.Connect)
            return false;

        return thread?.Type switch
        {
            null => true,
            ThreadType.PublicThread or ThreadType.NewsThread => true,
            ThreadType.PrivateThread => permissions.ManageThreads || await isThreadMember(thread, member.Id),
            _ => false,
        };
    }

    private static Embed QuoteEmbed(ulong guildId, IGuildChannel source, IMessage message, IUser requester)
    {
        var messageLink = "https://discordapp.com/channels/" + guildId + "/" + source.Id + "/" + message.Id;

        var msgContent = message.Content;

        if (msgContent != null)
        {
            msgContent = msgContent.Truncate(1020);

            var regex = new Regex(@"\[([^\[\]\(\)]*)\]\((.*?)\)");
            var matches = regex.Matches(msgContent);

            foreach (var match in matches as IEnumerable<Match>)
            {
                msgContent = msgContent.Replace(match.Value, $"\\{match.Value}");
            }
        }

        var msgAttachment = string.Empty;
        if (message.Attachments?.Count > 0) msgAttachment = "\t📸";
        var builder = new EmbedBuilder()
            .WithColor(new Color(200, 128, 128))
            .WithTimestamp(message.Timestamp)
            .FooterQuoteBy(requester, source)
            .AddAuthor(message.Author);
        if (msgContent == string.Empty && msgAttachment != string.Empty) msgContent = "📸";

        msgContent += $"\n\n***[Linkback]({messageLink})***";
        builder.Description = msgContent;

        return builder.Build();
    }
}
