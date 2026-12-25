using System.Text;
using Discord.Commands;
using DiscordBot.Services;
using DiscordBot.Settings;
using DiscordBot.Attributes;

namespace DiscordBot.Modules.Utils;

[Group("UserModule"), Alias("")]
public class SearchModule : ModuleBase
{
    public ILoggingService LoggingService { get; set; } = null!;
    public BotSettings Settings { get; set; } = null!;
    public UpdateService UpdateService { get; set; } = null!;
    public SearchService SearchService { get; set; } = null!;

    [Command("Search"), Priority(25)]
    [Summary("Searches DuckDuckGo for results. Syntax: !search c# lambda help")]
    [Alias("s", "ddg")]
    public async Task SearchResults(params string[] messages)
    {
        StringBuilder sb = new();
        foreach (var msg in messages)
            sb.Append(msg).Append(" ");
        await SearchResults(sb.ToString());
    }

    [Command("Search"), HideFromHelp]
    [Summary("Searches DuckDuckGo for web results. Syntax : !search \"query\" resNum site")]
    [Alias("s", "ddg")]
    public async Task SearchResults(string query, uint resNum = 3, string site = "")
    {
        await ReplyAsync(embed: SearchService.WebSearchCard(query, resNum, site));
    }

    [Command("Manual"), Priority(8)]
    [Summary("Searches Unity3D manual for results. Syntax : !manual \"query\"")]
    public async Task SearchManual(params string[] queries)
    {
        var pages = await UpdateService.GetManualDatabase();
        var query = string.Join(" ", queries);
        var match = SearchService.FindBestMatch(query, pages!, SearchService.ManualBaseUrl);

        if (match != null)
        {
            var card = SearchService.DocCard(match);
            var message = await ReplyAsync(embed: card.Build());

            if (SearchService.DescribeManualPage(card, match))
                await message.ModifyAsync(msg => msg.Embed = card.Build());
        }
        else
            await ReplyAsync("No Results Found.").DeleteAfterSeconds(seconds: 10)!;
    }

    [Command("Doc"), Priority(9)]
    [Summary("Searches Unity3D API for results. Syntax : !api \"query\"")]
    [Alias("ref", "reference", "api", "docs")]
    public async Task SearchApi(params string[] queries)
    {
        var pages = await UpdateService.GetApiDatabase();
        var query = string.Join(" ", queries);
        var match = SearchService.FindBestMatch(query, pages!, SearchService.ApiBaseUrl);

        if (match != null)
        {
            var card = SearchService.DocCard(match);
            var message = await ReplyAsync(embed: card.Build());

            SearchService.DescribeApiPage(card, match);
            await message.ModifyAsync(msg => msg.Embed = card.Build());
        }
        else
            await ReplyAsync("No Results Found.").DeleteAfterSeconds(seconds: 10)!;
    }

    [Command("Wiki"), Priority(26)]
    [Summary("Searches Wikipedia. Syntax : !wiki \"query\"")]
    [Alias("wikipedia")]
    public async Task SearchWikipedia([Remainder] string query)
    {
        var article = await UpdateService.DownloadWikipediaArticle(query);

        if (article.url == null)
        {
            await ReplyAsync(SearchService.NoArticles(query), allowedMentions: AllowedMentions.None);
            return;
        }

        await ReplyAsync(embed: SearchService.WikipediaCard(article.name!, article.extract!, article.url!));
    }
}
