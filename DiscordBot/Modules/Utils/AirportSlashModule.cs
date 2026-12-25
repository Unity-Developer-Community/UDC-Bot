using Discord.Interactions;

namespace DiscordBot.Modules.Utils;

public class AirportSlashModule : InteractionModuleBase<SocketInteractionContext>
{
    public AirportService AirportService { get; set; } = null!;

    [SlashCommand("fly", "Find a flight from one city to another")]
    public async Task Fly(
        [Summary("from", "City to leave from")] [MaxLength(100)] string from,
        [Summary("to", "City to fly to")] [MaxLength(100)] string to)
    {
        if (AirportService.ChannelRefusal(Context.Interaction.ChannelId ?? 0) is { } refusal)
        {
            await RespondAsync(refusal, ephemeral: true);
            return;
        }

        await Context.Interaction.DeferAndRunAsync("fly", async () =>
        {
            IUserMessage? message = null;
            var failedFor = await AirportService.FindFlightAsync(from, to, async card =>
            {
                if (message == null)
                    message = await FollowupAsync(embed: card);
                else
                    await message.ModifyAsync(x => x.Embed = card);
            });
            if (failedFor is { } delay && message != null)
                await (message.DeleteAfterSeconds(delay.TotalSeconds) ?? Task.CompletedTask);
        });
    }
}
