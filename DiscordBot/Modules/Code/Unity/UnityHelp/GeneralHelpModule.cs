using Discord.Commands;
using DiscordBot.Services;
using DiscordBot.Services.Moderation;
using DiscordBot.Settings;
using DiscordBot.Utils;

namespace DiscordBot.Modules.Code.Unity.UnityHelp;

public class GeneralHelpModule : ModuleBase
{
    public BotDeletionRegistry BotDeletions { get; set; } = null!;
    #region Dependency Injection

    public BotSettings BotSettings { get; set; } = null!;
    public IWebClient WebClient { get; set; } = null!;

    #endregion // Dependency Injection

    [Command("error")]
    [Summary("Uses a C# error code, or Unity error code and returns a link to appropriate documentation.")]
    public async Task RespondWithErrorDocumentation(string error)
    {
        if (Context.User.IsUserBotOrWebhook())
            return;

        var (card, failure) = await ErrorCodeDocs.LookUp(WebClient, error, Context.User);
        if (failure != null)
            await respondFailure(failure);
        else if (card != null)
            await ReplyAsync(string.Empty, false, card);
    }


    private async Task respondFailure(string errorMessage)
    {
        await (ReplyAsync(errorMessage, allowedMentions: AllowedMentions.None).DeleteAfterSeconds(30) ?? Task.CompletedTask);
        await Context.Message.DeleteCommandMessageAsync(BotDeletions, TimeSpan.FromSeconds(30));
    }
}