using Discord.Interactions;
using DiscordBot.Services.Profiles;

namespace DiscordBot.Modules.Profiles;

public class KarmaInteractiveModule : InteractionModuleBase<SocketInteractionContext>
{
    public KarmaService KarmaService { get; set; } = null!;

    // Guild commands only, so the caller is a member. The author of the message may not be a cached one.
    [MessageCommand("Thank")]
    public async Task Thank(IMessage message)
    {
        var channel = Context.Channel
                      ?? await KarmaService.FindChannelAsync(Context.Interaction.ChannelId!.Value);

        var refusal = KarmaService.RefuseThank((IGuildUser)Context.User, message.Author);
        if (refusal != null)
        {
            await RespondAsync(refusal, ephemeral: true);
            return;
        }

        // In a complaint ticket only the caller sees the reply.
        var isPrivate = KarmaService.IsPrivate(channel);
        await Context.Interaction.DeferAndRunAsync("thank", async () =>
        {
            var announcement = await KarmaService.ThankAsync(Context.User, message.Author);
            await FollowupAsync(announcement, ephemeral: isPrivate, allowedMentions: AllowedMentions.None);
            await KarmaService.LogThankAsync(announcement, channel);
        }, ephemeral: isPrivate);
    }
}
