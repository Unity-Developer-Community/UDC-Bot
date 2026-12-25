using DiscordBot.Settings;

namespace DiscordBot.Services.Server;

/// <summary>Opens the private channels of complaints.</summary>
public sealed class TicketService(BotSettings settings)
{
    internal static string ComplaintChannelName(string prefix, ulong userId) =>
        $"{prefix}-{userId.ToString().GetSha256()[..8]}".ToLower().Replace(" ", "-");

    /// <summary>
    /// The member's complaint channel: a new one only the member, the moderators and the bot can see, or the one already
    /// open, with <c>Opened</c> false.
    /// </summary>
    public async Task<(bool Opened, ulong ChannelId)> OpenComplaintAsync(IGuild guild, IUser user, IUser bot)
    {
        var categoryExist = (await guild.GetCategoriesAsync()).Any(category => category.Id == settings.Channels.ComplaintCategoryId);

        var channelName = ComplaintChannelName(settings.Channels.ComplaintPrefix, user.Id);

        var channels = await guild.GetChannelsAsync();
        // Check if channel with same name already exist in the Complaint Category (if it exists).
        var existing = channels.FirstOrDefault(channel => channel.Name == channelName &&
            (!categoryExist || ((INestedChannel)channel).CategoryId == settings.Channels.ComplaintCategoryId));
        if (existing != null)
            return (false, existing.Id);

        var newChannel = await guild.CreateTextChannelAsync(channelName, x =>
        {
            if (categoryExist) x.CategoryId = settings.Channels.ComplaintCategoryId;
        });

        var userPerms = new OverwritePermissions(viewChannel: PermValue.Allow);
        var modRole = guild.Roles.First(r => r.Id == settings.Roles.Moderator);
        await newChannel.AddPermissionOverwriteAsync(guild.EveryoneRole, new OverwritePermissions(viewChannel: PermValue.Deny));
        await newChannel.AddPermissionOverwriteAsync(user, userPerms);
        await newChannel.AddPermissionOverwriteAsync(modRole, userPerms);
        await newChannel.AddPermissionOverwriteAsync(bot, userPerms);

        await newChannel.SendMessageAsync(
            $"The content of this conversation will stay strictly between you {user.Mention} and the {modRole.Mention}.\n" +
            "Please stay civil, any insults or offensive language could see you punished.\n" +
            "Do not ping anyone and wait until a staff member is free to examine your complaint.");
        await newChannel.SendMessageAsync("A staff member will be able to close this chat by doing `!ticket close`.");
        return (true, newChannel.Id);
    }
}
