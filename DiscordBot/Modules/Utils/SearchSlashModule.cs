using Discord.Interactions;
using DiscordBot.Services;

namespace DiscordBot.Modules.Utils;

public class SearchSlashModule : InteractionModuleBase<SocketInteractionContext>
{
    private const string NoResults = "No Results Found.";

    public SearchService SearchService { get; set; } = null!;
    public UpdateService UpdateService { get; set; } = null!;

    [SlashCommand("search", "Search the web with DuckDuckGo")]
    public Task Search(
        [Summary("query", "What to search for")] [MaxLength(200)] string query,
        [Summary("results", "How many results (default 3)")] [MinValue(1)] [MaxValue(5)] int results = 3,
        [Summary("site", "Only search this site, for example unity.com")] [MaxLength(100)] string site = "") =>
        Context.Interaction.DeferAndRunAsync("search", async () =>
            await FollowupAsync(embed: SearchService.WebSearchCard(query, (uint)results, site)));

    [SlashCommand("docs", "Search the Unity scripting reference")]
    public Task Docs([Summary("query", "A class or member, for example Rigidbody.AddForce")] [MaxLength(100)] string query) =>
        Context.Interaction.DeferAndRunAsync("docs", async () =>
        {
            var pages = await UpdateService.GetApiDatabase();
            var match = SearchService.FindBestMatch(query, pages!, SearchService.ApiBaseUrl);
            if (match == null)
            {
                await FollowupAsync(NoResults);
                return;
            }

            var card = SearchService.DocCard(match);
            SearchService.DescribeApiPage(card, match);
            await FollowupAsync(embed: card.Build());
        });

    [SlashCommand("manual", "Search the Unity manual")]
    public Task Manual([Summary("query", "A manual topic, for example prefabs")] [MaxLength(100)] string query) =>
        Context.Interaction.DeferAndRunAsync("manual", async () =>
        {
            var pages = await UpdateService.GetManualDatabase();
            var match = SearchService.FindBestMatch(query, pages!, SearchService.ManualBaseUrl);
            if (match == null)
            {
                await FollowupAsync(NoResults);
                return;
            }

            var card = SearchService.DocCard(match);
            SearchService.DescribeManualPage(card, match);
            await FollowupAsync(embed: card.Build());
        });

    [SlashCommand("wiki", "Search Wikipedia")]
    public Task Wiki([Summary("query", "What to look up")] [MaxLength(200)] string query) =>
        Context.Interaction.DeferAndRunAsync("wiki", async () =>
        {
            var article = await UpdateService.DownloadWikipediaArticle(query);
            if (article.url == null)
            {
                await FollowupAsync(SearchService.NoArticles(query), allowedMentions: AllowedMentions.None);
                return;
            }

            await FollowupAsync(embed: SearchService.WikipediaCard(article.name!, article.extract!, article.url!));
        });
}
