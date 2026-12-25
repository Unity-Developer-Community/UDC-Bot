using Discord.Interactions;
using DiscordBot.Utils;

namespace DiscordBot.Modules.Code.Unity.UnityHelp;

public class GeneralHelpSlashModule : InteractionModuleBase<SocketInteractionContext>
{
    public IWebClient WebClient { get; set; } = null!;

    [SlashCommand("error", "Find the documentation of a C# compiler error code")]
    public Task Error([Summary("code", "The error code, for example CS0103")] [MaxLength(20)] string code) =>
        Context.Interaction.DeferAndRunAsync("error", async () =>
        {
            var (card, failure) = await ErrorCodeDocs.LookUp(WebClient, code.Trim().ToUpperInvariant(), Context.User);
            if (card != null)
                await FollowupAsync(embed: card);
            else
                await FollowupAsync(failure ?? "Only C# compiler error codes, like CS0103, can be looked up.",
                    allowedMentions: AllowedMentions.None);
        });
}
