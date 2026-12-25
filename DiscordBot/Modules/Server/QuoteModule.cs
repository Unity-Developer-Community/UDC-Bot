using Discord.Commands;
using DiscordBot.Attributes;
using DiscordBot.Services.Moderation;

namespace DiscordBot.Modules.Server;

[Group("UserModule"), Alias("")]
public class QuoteModule : ModuleBase
{
    public BotDeletionRegistry BotDeletions { get; set; } = null!;
    public QuoteService QuoteService { get; set; } = null!;
    [Command("Quote"), HideFromHelp]
    public async Task QuoteMessageCommand(IMessageChannel channel, ulong messageId)
    {
        await QuoteMessage(messageId: messageId, channel: channel);
    }

    [Command("Quote"), Priority(10)]
    [Summary("Quote a message. Syntax : !quote messageid (#channel)")]
    public async Task QuoteMessageCommand(ulong messageId, ulong channel)
    {
        var targetChannel = await QuoteService.FindChannelAsync(channel) as IMessageChannel
                            ?? await QuoteService.FindChannelAsync(messageId) as IMessageChannel;
        if (targetChannel == null)
        {
            await Refuse();
            return;
        }

        if (targetChannel.Id == channel)
            await QuoteMessage(messageId, targetChannel);
        else
            await QuoteMessage(channel, targetChannel);
    }

    [Command("Quote"), HideFromHelp]
    [Summary("Quote a message. Syntax : !quote messageid (#channel)")]
    public async Task QuoteMessage(ulong messageId, IMessageChannel? channel = null)
    {
        channel ??= Context.Channel;
        var (outcome, _, embed) = await QuoteService.QuoteAsync(Context.Guild, Context.User, channel, Context.Channel.Id, messageId);
        switch (outcome)
        {
            case QuoteOutcome.Refused:
                await Refuse();
                return;
            case QuoteOutcome.BotMessage:
                await Context.Message.DeleteCommandMessageAsync(BotDeletions, TimeSpan.FromSeconds(2));
                return;
        }

        await ReplyAsync(embed: embed, allowedMentions: AllowedMentions.None);
        await Context.Message.DeleteCommandMessageAsync(BotDeletions, TimeSpan.FromSeconds(1.0));
    }

    private async Task Refuse()
    {
        await Context.Message.DeleteCommandMessageAsync(BotDeletions, TimeSpan.FromSeconds(1));
        await (ReplyAsync(QuoteService.Refusal).DeleteAfterSeconds(seconds: 4) ?? Task.CompletedTask);
    }
}
