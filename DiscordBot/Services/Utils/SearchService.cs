using System.Net;
using DiscordBot.Domain;
using HtmlAgilityPack;

namespace DiscordBot.Services.Utils;

public class SearchService
{
    public record SearchResult(string Title, string Url);

    public record DocSearchResult(string PageName, string Title, string BaseUrl, string? Description = null)
    {
        public string Url => $"{BaseUrl}/{PageName}.html";
    }

    public const string ManualBaseUrl = "https://docs.unity3d.com/Manual";
    public const string ApiBaseUrl = "https://docs.unity3d.com/ScriptReference";

    private static readonly Color SearchColor = new(81, 50, 169);

    /// <summary>The DuckDuckGo results for <paramref name="query"/>.</summary>
    public Embed WebSearchCard(string query, uint resNum = 3, string site = "")
    {
        var results = SearchDuckDuckGo(query, resNum, site);

        var resultTitle = string.Empty;
        for (int i = 0; i < results.Count; i++)
        {
            resultTitle += $"{i + 1}. {results[i].Title} [__Read More__]({results[i].Url})\n";
        }

        var searchQuery = "https://duckduckgo.com/html/?q=" + query.Replace(' ', '+');
        if (site != string.Empty) searchQuery += "+site:" + site;

        EmbedBuilder embedBuilder = new();
        embedBuilder.Title = $"Q: {WebUtility.UrlDecode(query)}";
        embedBuilder.AddField("Search Query", searchQuery);
        embedBuilder.AddField("Results", resultTitle.Length > 0 ? resultTitle : "No results found.", inline: false);
        embedBuilder.Color = SearchColor;
        embedBuilder.Footer = new EmbedFooterBuilder().WithText("Results sourced from DuckDuckGo.");
        return embedBuilder.Build();
    }

    /// <summary>The card of a manual or API page: its name and link, before the page is read.</summary>
    public static EmbedBuilder DocCard(DocSearchResult match)
    {
        EmbedBuilder embedBuilder = new();
        embedBuilder.Title = $"Found {match.PageName}";
        embedBuilder.Description = $"**{match.Title}** - [Read More..]({match.Url})";
        embedBuilder.Color = SearchColor;
        embedBuilder.Footer = new EmbedFooterBuilder().WithText("Results sourced from Unity3D Docs.");
        return embedBuilder;
    }

    /// <summary>Reads a manual page and puts its first paragraph on the card; false when it has none.</summary>
    public bool DescribeManualPage(EmbedBuilder card, DocSearchResult match)
    {
        var description = FetchPageDescription(match.Url, "//h1", "following-sibling::p");
        if (description == null) return false;

        card.WithDescription($"**Description:** {description}\n[Read More..]({match.Url})");
        return true;
    }

    /// <summary>Reads an API page and puts its description and manual link on the card.</summary>
    public void DescribeApiPage(EmbedBuilder card, DocSearchResult match)
    {
        var description = FetchPageDescription(match.Url, "//h3[contains(text(), 'Description')]", "following-sibling::p");
        var manualLink = FetchManualLink(match.Url);

        string descriptionString = description != null
            ? $"**Description:** {description}\n[Read More..]({match.Url})"
            : string.Empty;
        string manualLinkString = manualLink != null
            ? $"\n**Manual:** {manualLink}"
            : string.Empty;

        card.WithDescription(descriptionString + manualLinkString);
    }

    public static Embed WikipediaCard(string subject, string articleExtract, string articleUrl) => new EmbedBuilder()
        .WithTitle($"Wikipedia | {subject}")
        .WithDescription($"{articleExtract}")
        .WithUrl(articleUrl)
        .WithColor(new Color(0x33CC00))
        .Build();

    public static string NoArticles(string query) => $"No Articles for \"{query}\" were found.";

    public List<SearchResult> SearchDuckDuckGo(string query, uint maxResults = 3, string site = "")
    {
        maxResults = maxResults <= 5 ? maxResults : 5;
        var searchQuery = "https://duckduckgo.com/html/?q=" + query.Replace(' ', '+');
        if (site != string.Empty) searchQuery += "+site:" + site;

        var doc = new HtmlWeb().Load(searchQuery);
        var results = new List<SearchResult>();

        var nodes = doc.DocumentNode.SelectNodes("/html/body/div[1]/div[3]/div/div/div[*]/div/h2/a");
        if (nodes == null) return results;

        foreach (var row in nodes)
        {
            if (results.Count >= maxResults) break;

            row.Attributes["href"].Value = row.Attributes["href"].Value
                .Replace("//duckduckgo.com/l/?uddg=", string.Empty);

            if (row.Attributes["href"].Value.Contains("duckduckgo.com") ||
                row.Attributes["href"].Value.Contains("duck.co"))
                continue;

            var url = WebUtility.UrlDecode(row.Attributes["href"].Value);
            int andCount = url.Count(c => c == '&');
            url = url[..url.LastIndexOf('&')];

            var title = row.InnerText.Length > 60 ? $"{row.InnerText[..60]}.." : row.InnerText;
            results.Add(new SearchResult(title, url + (andCount > 1 ? "~" : string.Empty)));
        }

        return results;
    }

    public DocSearchResult? FindBestMatch(string query, DocEntry[] database, string baseUrl)
    {
        var minimumScore = double.MaxValue;
        DocEntry? mostSimilarPage = null;

        foreach (var p in database)
        {
            var curScore = CalculateScore(p.Title, query);
            if (curScore < minimumScore)
            {
                minimumScore = curScore;
                mostSimilarPage = p;
            }
        }

        if (mostSimilarPage == null) return null;
        return new DocSearchResult(mostSimilarPage.PageName, mostSimilarPage.Title, baseUrl);
    }

    public string? FetchPageDescription(string url, string descriptionXPath, string? nextSiblingFilter = null)
    {
        var doc = new HtmlWeb().Load(url);
        var node = doc.DocumentNode.SelectSingleNode(descriptionXPath);
        if (node == null) return null;

        if (nextSiblingFilter != null)
            node = node.SelectSingleNode(nextSiblingFilter);

        node?.Descendants()
            .Where(n => n.GetAttributeValue("class", "").Contains("tooltip"))
            .ToList()
            .ForEach(n => n.Remove());

        var text = node?.InnerText;
        if (text != null && text.Length > 500)
            text = $"{text[..500]}..";

        return text;
    }

    public string? FetchManualLink(string url)
    {
        var doc = new HtmlWeb().Load(url);
        var manualLink = doc.DocumentNode.SelectSingleNode("//a[contains(@class, 'switch-link')]");
        if (manualLink == null || !manualLink.Attributes.Contains("title")) return null;

        var text = manualLink.GetAttributes("title").First().Value;
        var linkUrl = "https://docs.unity3d.com/" + manualLink.GetAttributeValue("href", "");
        return $"[{text}]({linkUrl})";
    }

    private double CalculateScore(string s1, string s2)
    {
        double curScore = 0;
        var i = 0;

        foreach (var q in s1.Split(' '))
        {
            foreach (var x in s2.Split(' '))
            {
                i++;
                if (x.Equals(q))
                    curScore -= 50;
                else
                    curScore += x.CalculateLevenshteinDistance(q);
            }
        }

        curScore /= i;
        return curScore;
    }
}
