using Discord.Commands;
using Discord.WebSocket;
using DiscordBot.Attributes;
using DiscordBot.Services;
using DiscordBot.Services.Moderation;
using DiscordBot.Settings;

namespace DiscordBot.Modules.Server;

[Group("UserModule"), Alias("")]
public class ServerModule : ModuleBase
{
    public BotDeletionRegistry BotDeletions { get; set; } = null!;
    public CommandHandlingService CommandHandlingService { get; set; } = null!;
    public ServerService ServerService { get; set; } = null!;
    public BotSettings Settings { get; set; } = null!;

    [Command("Help"), Priority(100)]
    [Summary("Does what you see now.")]
    [Alias("command", "commands")]
    public async Task DisplayHelp()
    {
        var commandMessages = CommandHandlingService.GetCommandListMessages("UserModule", false, true, false)
            .Append($"-# Most of these are also slash commands: type `/` or use `/help`. " +
                    $"If `{Settings.Prefix}` commands get no answer, start with a mention instead: `@{Context.Client.CurrentUser.Username} help`.")
            .ToList();
        if (Context.Channel.Id != Settings.Channels.BotCommands.Id)
        {
            try
            {
                foreach (var message in commandMessages)
                {
                    await Context.User.SendMessageAsync(message);
                }
            }
            catch (Exception)
            {
                await ReplyAsync($"Your direct messages are disabled, please use <#{Settings.Channels.BotCommands.Id}> instead!").DeleteAfterSeconds(10)!;
            }
        }
        else
        {
            foreach (var message in commandMessages)
            {
                await ReplyAsync(message);
            }
        }
        await Context.Message.DeleteCommandMessageAsync(BotDeletions);
    }

    [Command("Ping"), Priority(98)]
    [Summary("Bot latency.")]
    [Alias("pong")]
    public async Task Ping()
    {
        var message = await ReplyAsync("Pong");
        var time = message.CreatedAt.Subtract(Context.Message.Timestamp);
        await message.ModifyAsync(m =>
            m.Content = $"Pong (**{time.TotalMilliseconds}** *ms* / gateway **{ServerService.GetGatewayPing()}** *ms*)");
        await message.DeleteAfterTime(seconds: 10)!;

        await Context.Message.DeleteCommandMessageAsync(BotDeletions, TimeSpan.FromSeconds(5));
    }

    [Command("Members"), Priority(90)]
    [Summary("Current member count.")]
    [Alias("MemberCount")]
    public async Task MemberCount()
    {
        await ReplyAsync(
            $"We currently have {((SocketGuild)Context.Guild).MemberCount - 1} members. Let's keep on growing as the strong community we are :muscle:");
    }
}
