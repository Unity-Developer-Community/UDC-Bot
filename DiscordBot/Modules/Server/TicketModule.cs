using Discord.Commands;
using DiscordBot.Attributes;
using DiscordBot.Services;
using DiscordBot.Services.Moderation;
using DiscordBot.Settings;

// ReSharper disable all UnusedMember.Local
namespace DiscordBot.Modules.Server;

public class TicketModule : ModuleBase
{
    public BotDeletionRegistry BotDeletions { get; set; } = null!;
    #region Dependency Injection

    public CommandHandlingService CommandHandlingService { get; set; } = null!;
    public BotSettings Settings { get; set; } = null!;
    public TicketService TicketService { get; set; } = null!;

    #endregion

    /// <summary>
    ///     Creates a private channel only accessable by the mods, admins, and the user who used the command.
    ///     One command, no args, simple.
    /// </summary>
    [Command("Complain"), Alias("complains", "complaint"), Summary("Opens a private channel to complain.")]
    public async Task Complaint()
    {
        await Context.Message.DeleteCommandMessageAsync(BotDeletions);

        var (opened, _) = await TicketService.OpenComplaintAsync(Context.Guild, Context.User, Context.Client.CurrentUser);
        if (!opened)
        {
            await ReplyAsync($"{Context.User.Mention}, you already have an open complaint! Please use that channel!")
                .DeleteAfterSeconds(15)!;
        }
    }

    /// <summary>
    ///     Archives the ticket.
    /// </summary>
    [Command("Ticket Close"), Alias("Ticket end", "Ticket done", "Ticket archive"), Summary("Closes the ticket.")]
    [RequireModerator]
    public async Task Close()
    {
        await Context.Message.DeleteCommandMessageAsync(BotDeletions);

        if (!Context.Channel.Name.StartsWith(Settings.Channels.ComplaintPrefix.ToLower())) return;

        var closedCategoryId = Settings.Channels.ClosedComplaintCategoryId;
        var categoryExist = (await Context.Guild.GetCategoriesAsync()).Any(category => category.Id == closedCategoryId);
        var categoryFull = categoryExist && IsCategoryFull(
            (await Context.Guild.GetChannelsAsync()).Select(c => (c as INestedChannel)?.CategoryId), closedCategoryId);

        var currentChannel = await Context.Guild.GetChannelAsync(Context.Channel.Id);

        // Remove the override permissions for the user who opened the complaint.
        foreach (var a in currentChannel.PermissionOverwrites)
        {
            if (a.TargetType != PermissionTarget.User) continue;

            // Not Guild.GetUserAsync: it returns null when the complainant has left the server.
            var user = await Context.Client.GetUserAsync(a.TargetId);
            if (user == null) continue;
            await currentChannel.RemovePermissionOverwriteAsync(user);
        }

        var newName = Settings.Channels.ClosedComplaintPrefix + currentChannel.Name;
        // Separate requests: if Discord refuses the move, the rename still happens.
        await currentChannel.ModifyAsync(x => x.Name = newName);

        if (!categoryExist) return;
        if (!categoryFull)
            await currentChannel.ModifyAsync(x => x.CategoryId = closedCategoryId);
        else
            await ReplyAsync($"The closed tickets category is full ({MaxChannelsPerCategory} channels), so this ticket stays here. " +
                             "Delete old closed tickets to make room.");
    }

    /// <summary>
    ///     Delete the ticket.
    /// </summary>
    [Command("Ticket Delete"), Summary("Deletes the ticket.")]
    [RequireAdmin]
    private async Task Delete()
    {
        await Context.Message.DeleteCommandMessageAsync(BotDeletions);

        if (Context.Channel.Name.StartsWith(Settings.Channels.ComplaintPrefix.ToLower()) ||
            Context.Channel.Name.StartsWith(Settings.Channels.ClosedComplaintPrefix.ToLower()))
        {
            await Context.Guild.GetChannelAsync(Context.Channel.Id).Result.DeleteAsync();
        }
    }

    /// <summary>
    ///     Discord refuses to move a channel into a category that already holds this many.
    /// </summary>
    internal const int MaxChannelsPerCategory = 50;

    internal static bool IsCategoryFull(IEnumerable<ulong?> channelCategoryIds, ulong categoryId) =>
        channelCategoryIds.Count(id => id == categoryId) >= MaxChannelsPerCategory;

    #region CommandList
    [RequireModerator]
    [Summary("Does what you see now.")]
    [Command("Ticket Help")]
    public async Task TicketHelp()
    {
        foreach (var message in CommandHandlingService.GetCommandListMessages("TicketModule", true, true, false))
        {
            await ReplyAsync(message);
        }
    }
    #endregion
}