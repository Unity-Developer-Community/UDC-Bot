using DiscordBot.Utils;
using HtmlAgilityPack;

namespace DiscordBot.Services.Code;

/// <summary>Finds the documentation of a compiler error code.</summary>
public static class ErrorCodeDocs
{
    /// <summary>
    /// The card for <paramref name="error"/>, or why there is none. Both are null for a code that isn't a C# one, which
    /// there is nothing to look up for.
    /// </summary>
    public static async Task<(Embed? Card, string? Failure)> LookUp(IWebClient webClient, string error, IUser requester)
    {
        // If we're dealing with C# error
        if (!error.StartsWith("CS"))
            return (null, null);

        // an array of potential url
        List<string> urls = new()
        {
            "https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/compiler-messages/",
            "https://docs.microsoft.com/en-us/dotnet/csharp/misc/"
        };

        HtmlDocument? errorPage = null;
        string? usedUrl = null;

        foreach (var url in urls)
        {
            errorPage = await webClient.GetHtmlDocument($"{url}{error}");
            if (errorPage == null || errorPage.DocumentNode.InnerHtml.Contains("Page not found"))
            {
                continue;
            }
            usedUrl = url;
            break;
        }

        if (errorPage == null)
            return (null, $"Failed to locate {error} error page, however you should try google the error code, there is likely documentation for it.");

        var notFound = $"Couldn't find documentation for error code {error}.";
        // Both addresses answered "Page not found".
        if (usedUrl == null)
            return (null, notFound);

        // We try to pull the first header and pray it contains the error code
        // We grab the first h1 inside the "main" tag, or has class main-column
        string header = errorPage.DocumentNode.SelectSingleNode("//main//h1")?
            .InnerText ?? string.Empty;
        // Attempt to grab the first paragraph inside a class with the id "main"
        string summary = errorPage.DocumentNode.SelectSingleNode("//main//p")?
            .InnerText ?? string.Empty;

        if (string.IsNullOrEmpty(header))
            return (null, notFound);

        // Construct an Embed, Title "C# Error Code: {error}", Description: {summary}, with a link to {url}{error}
        var embed = new EmbedBuilder()
            .WithTitle($"C# Error Code: {error}")
            .WithDescription(summary)
            .WithUrl($"{usedUrl}{error}")
            .FooterRequestedBy(requester)
            .Build();

        return (embed, null);
    }
}
