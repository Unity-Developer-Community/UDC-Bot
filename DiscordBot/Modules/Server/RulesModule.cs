using Discord.Commands;
using Discord.WebSocket;
using DiscordBot.Services;
using DiscordBot.Services.Moderation;
using DiscordBot.Settings;
using DiscordBot.Attributes;

namespace DiscordBot.Modules.Server;

[Group("UserModule"), Alias("")]
public class RulesModule : ModuleBase
{
    public BotDeletionRegistry BotDeletions { get; set; } = null!;
    public WelcomeService WelcomeService { get; set; } = null!;
    public UpdateService UpdateService { get; set; } = null!;
    public Rules Rules { get; set; } = null!;

    [Command("Rules"), Priority(1)]
    [Summary("Rules of current channel by DM.")]
    public async Task RulesCommand()
    {
        await RulesCommand(Context.Channel);
        await Context.Message.DeleteCommandMessageAsync(BotDeletions);
    }

    [Command("Rules"), Priority(99)]
    [Summary("Rules of the mentioned channel by DM. !rules #channel")]
    [Alias("rule")]
    public async Task RulesCommand(IMessageChannel channel)
    {
        var rule = Rules.Channel.FirstOrDefault(x => x.Id == channel.Id) ?? new ChannelData();
        var dm = await Context.User.CreateDMChannelAsync();
        bool sentMessage = false;

        sentMessage = await dm.TrySendMessage(RulesText.ForChannel(rule, channel.Name, "!globalrules"));
        if (!sentMessage)
            await ReplyAsync("Could not send rules, your DMs are disabled.").DeleteAfterSeconds(seconds: 10)!;
    }

    [Command("GlobalRules"), Priority(99)]
    [Summary("Global Rules by DM.")]
    public async Task GlobalRules(int seconds = 60)
    {
        var globalRules = RulesText.Global(Rules);
        var dm = await Context.User.CreateDMChannelAsync();
        await Context.Message.DeleteCommandMessageAsync(BotDeletions);
        if (!await dm.TrySendMessage(globalRules))
        {
            await ReplyAsync("Could not send rules, your DMs are disabled.").DeleteAfterSeconds(seconds: 10)!;
        }
    }

    [Command("Welcome"), Priority(1)]
    [Summary("Condensed version of the rules and links to quality resources.")]
    public async Task ServerWelcome()
    {
        if (!await WelcomeService.DMFormattedWelcome((Context.User as SocketGuildUser)!))
        {
            await ReplyAsync("Could not send welcome, your DMs are disabled.").DeleteAfterSeconds(seconds: 2)!;
        }
        await Context.Message.DeleteCommandMessageAsync(BotDeletions, TimeSpan.FromSeconds(4));
    }

    [Command("Channels"), Priority(92)]
    [Summary("Description of the channels by DM.")]
    public async Task ChannelsDescription()
    {
        var list = await RulesText.ChannelList(Rules, Context.Guild);

        var dm = await Context.User.CreateDMChannelAsync();

        var messages = list.MessageSplitToSize();
        await Context.Message.DeleteCommandMessageAsync(BotDeletions);
        foreach (var message in messages)
        {
            if (!await dm.TrySendMessage(message))
            {
                await ReplyAsync("Could not send channel descriptions, your DMs are disabled.").DeleteAfterSeconds(seconds: 10)!;
                break;
            }
        }
    }

    [Command("FAQ")]
    [Summary("Searches UDC FAQs. Syntax : !faq \"query\"")]
    public async Task SearchFaqs(params string[] queries)
    {
        var faqDataList = UpdateService.GetFaqData();

        if (queries.Length == 1 && FaqSearch.ParseNumber(queries[0]) > 0)
        {
            var id = FaqSearch.ParseNumber(queries[0]) - 1;
            if (id < faqDataList.Count)
                await ReplyAsync(embed: FaqSearch.Card(faqDataList[id]));
            else
                await ReplyAsync(FaqSearch.InvalidNumber);
        }
        else if (queries.Length > 0 && !(queries.Length == 1 && queries[0].Equals("list")))
        {
            var mostSimilarFaq = FaqSearch.Closest(faqDataList, string.Join(" ", queries));
            if (mostSimilarFaq != null)
                await ReplyAsync(embed: FaqSearch.Card(mostSimilarFaq));
            else
                await ReplyAsync(FaqSearch.NothingFound);
        }
        else
            await ReplyAsync(FaqSearch.List(faqDataList)).DeleteAfterTime(minutes: 3)!;
    }
}
