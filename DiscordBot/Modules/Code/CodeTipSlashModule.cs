using Discord.Interactions;
using DiscordBot.Services.Code;

namespace DiscordBot.Modules.Code;

public class CodeTipSlashModule : InteractionModuleBase<SocketInteractionContext>
{
    [SlashCommand("codetip", "Show how to format code in a message")]
    public async Task CodeTip([Summary("user", "Who to show it to")] IUser? user = null)
    {
        await RespondAsync(CodeTipMessage.For(user),
            allowedMentions: new AllowedMentions { UserIds = user == null ? [] : [user.Id] });
        await ((await GetOriginalResponseAsync()).DeleteAfterSeconds(seconds: 60) ?? Task.CompletedTask);
    }
}
