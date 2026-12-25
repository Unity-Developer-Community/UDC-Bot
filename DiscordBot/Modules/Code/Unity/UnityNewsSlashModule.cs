using Discord.Interactions;
using DiscordBot.Services;

namespace DiscordBot.Modules.Code.Unity;

public class UnityNewsSlashModule : InteractionModuleBase<SocketInteractionContext>
{
    public FeedService FeedService { get; set; } = null!;
    public UpdateService UpdateService { get; set; } = null!;

    [SlashCommand("blog", "Where the Unity blog posts are, with the latest one")]
    public Task Blog() =>
        Context.Interaction.DeferAndRunAsync("blog", async () =>
        {
            await FeedService.BlogCommandAsync(UpdateService.GetFeedData(), Context.Channel);
            await FollowupAsync("Posted below.", ephemeral: true);
        }, ephemeral: true);
}
