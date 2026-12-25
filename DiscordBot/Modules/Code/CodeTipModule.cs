using Discord.Commands;
using DiscordBot.Services;
using DiscordBot.Services.Moderation;

namespace DiscordBot.Modules.Code;

[Group("UserModule"), Alias("")]
public class CodeTipModule : ModuleBase
{
    public BotDeletionRegistry BotDeletions { get; set; } = null!;

    [Command("CodeTip"), Priority(20)]
    [Summary("Show code formatting example. Syntax: !codetip userToPing(optional)")]
    [Alias("codetips")]
    public async Task CodeTip(IUser? user = null)
    {
        var message = CodeTipMessage.For(user);
        await Context.Message.DeleteCommandMessageAsync(BotDeletions);
        await ReplyAsync(message).DeleteAfterSeconds(seconds: 60)!;
    }
}
