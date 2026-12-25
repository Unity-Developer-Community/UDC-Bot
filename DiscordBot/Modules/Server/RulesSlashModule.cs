using Discord.Interactions;
using DiscordBot.Services;
using DiscordBot.Settings;

namespace DiscordBot.Modules.Server;

public class RulesSlashModule : InteractionModuleBase<SocketInteractionContext>
{
    public Rules Rules { get; set; } = null!;
    public UpdateService UpdateService { get; set; } = null!;

    [SlashCommand("rules", "The rules of a channel, only for you")]
    public async Task ChannelRules([Summary("channel", "The channel (this one if left empty)")] IChannel? channel = null)
    {
        var id = channel?.Id ?? Context.Interaction.ChannelId;
        var rule = Rules.Channel.FirstOrDefault(x => x.Id == id) ?? new ChannelData();
        await RespondInPagesAsync(RulesText.ForChannel(rule, channel?.Name ?? Context.Channel?.Name ?? "this", "/global-rules"));
    }

    [SlashCommand("global-rules", "The server's rules, only for you")]
    public Task GlobalRules() => RespondInPagesAsync(RulesText.Global(Rules));

    [SlashCommand("channels", "What the channels are for, only for you")]
    public async Task Channels() => await RespondInPagesAsync(await RulesText.ChannelList(Rules, Context.Guild));

    [SlashCommand("server-faq", "Answers to frequent questions about the server")]
    public async Task ServerFaq(
        [Summary("query", "Words to search for, or a number from the list (the list if left empty)")] string query = "")
    {
        var faqs = UpdateService.GetFaqData();
        query = query.Trim();
        if (query.Length == 0 || query == "list")
        {
            await RespondInPagesAsync(FaqSearch.List(faqs));
            return;
        }

        var number = FaqSearch.ParseNumber(query);
        var faq = number > 0 ? faqs.ElementAtOrDefault(number - 1) : FaqSearch.Closest(faqs, query);
        if (faq == null)
            await RespondAsync(number > 0 ? FaqSearch.InvalidNumber : FaqSearch.NothingFound, ephemeral: true);
        else
            await RespondAsync(embed: FaqSearch.Card(faq));
    }

    private async Task RespondInPagesAsync(string text)
    {
        var pages = text.MessageSplit().Where(page => !string.IsNullOrWhiteSpace(page)).ToList();
        await RespondAsync(pages.FirstOrDefault() ?? "There is nothing to show.", ephemeral: true,
            allowedMentions: AllowedMentions.None);
        foreach (var page in pages.Skip(1))
            await FollowupAsync(page, ephemeral: true, allowedMentions: AllowedMentions.None);
    }
}
