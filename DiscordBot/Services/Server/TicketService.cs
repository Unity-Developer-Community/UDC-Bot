using DiscordBot.Settings;

namespace DiscordBot.Services.Server;

/// <summary>Opens the private channels of complaints.</summary>
public sealed class TicketService(BotSettings settings)
{
    internal static string ComplaintChannelName(string prefix, ulong userId) =>
        $"{prefix}-{userId.ToString().GetSha256()[..8]}".ToLower().Replace(" ", "-");

    /// <summary>
    /// The overwrites of a new complaint channel: nobody but the member, the moderators and the bot sees it. The rest of
    /// <paramref name="categoryOverwrites"/> is kept, as giving a new channel any overwrite stops Discord copying them.
    /// </summary>
    internal static List<Overwrite> ComplaintOverwrites(IEnumerable<Overwrite> categoryOverwrites, ulong everyoneRoleId,
        ulong userId, ulong moderatorRoleId, ulong botId)
    {
        var view = new OverwritePermissions(viewChannel: PermValue.Allow);
        Overwrite[] own =
        [
            new(everyoneRoleId, PermissionTarget.Role, new OverwritePermissions(viewChannel: PermValue.Deny)),
            new(userId, PermissionTarget.User, view),
            new(moderatorRoleId, PermissionTarget.Role, view),
            new(botId, PermissionTarget.User, view),
        ];

        return categoryOverwrites.Where(kept => own.All(x => x.TargetId != kept.TargetId)).Concat(own).ToList();
    }

    /// <summary>
    /// The member's complaint channel: a new one only the member, the moderators and the bot can see, or the one already
    /// open, with <c>Opened</c> false.
    /// </summary>
    public async Task<(bool Opened, ulong ChannelId)> OpenComplaintAsync(IGuild guild, IUser user, IUser bot)
    {
        var category = (await guild.GetCategoriesAsync()).FirstOrDefault(c => c.Id == settings.Channels.ComplaintCategoryId);

        var channelName = ComplaintChannelName(settings.Channels.ComplaintPrefix, user.Id);

        var channels = await guild.GetChannelsAsync();
        // Check if channel with same name already exist in the Complaint Category (if it exists).
        var existing = channels.FirstOrDefault(channel => channel.Name == channelName &&
            (category == null || ((INestedChannel)channel).CategoryId == category.Id));
        if (existing != null)
            return (false, existing.Id);

        var modRole = guild.Roles.First(r => r.Id == settings.Roles.Moderator);
        // Set when creating the channel, so it is never visible to everyone.
        var newChannel = await guild.CreateTextChannelAsync(channelName, x =>
        {
            if (category != null) x.CategoryId = category.Id;
            x.PermissionOverwrites = ComplaintOverwrites(category?.PermissionOverwrites ?? [], guild.EveryoneRole.Id,
                user.Id, modRole.Id, bot.Id);
        });

        await newChannel.SendMessageAsync(
            $"The content of this conversation will stay strictly between you {user.Mention} and the {modRole.Mention}.\n" +
            "Please stay civil, any insults or offensive language could see you punished.\n" +
            "Do not ping anyone and wait until a staff member is free to examine your complaint.");
        await newChannel.SendMessageAsync("A staff member will be able to close this chat by doing `!ticket close`.");
        return (true, newChannel.Id);
    }
}
