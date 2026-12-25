using Discord.Interactions;

namespace DiscordBot.Modules.Server;

public class TicketSlashModule : InteractionModuleBase<SocketInteractionContext>
{
    public TicketService TicketService { get; set; } = null!;

    [SlashCommand("complain", "Open a private channel to talk to the moderators")]
    public Task Complain() =>
        Context.Interaction.DeferAndRunAsync("complain", async () =>
        {
            var (opened, channelId) = await TicketService.OpenComplaintAsync(Context.Guild, Context.User, Context.Client.CurrentUser);
            await FollowupAsync(opened
                ? $"Your private complaint channel is <#{channelId}>."
                : $"You already have an open complaint! Please use <#{channelId}>.", ephemeral: true);
        }, ephemeral: true);
}
