using System.Reflection;
using Discord;
using DiscordBot.Services.Code;
using DiscordBot.Utils;
using HtmlAgilityPack;

namespace DiscordBot.Tests.Services;

public class ErrorCodeDocsTests
{
    private const string First = "https://learn.microsoft.com/en-us/dotnet/csharp/language-reference/compiler-messages/CS0012";
    private const string Second = "https://docs.microsoft.com/en-us/dotnet/csharp/misc/CS0012";
    private const string NotFound = "<main><h1>Page not found</h1></main>";
    private const string Found = "<main><h1>Compiler Error CS0012</h1><p>The type is not referenced.</p></main>";

    [Fact]
    public async Task FirstPageFound_LinksIt()
    {
        var (card, failure) = await LookUp(Found, NotFound);

        Assert.Null(failure);
        Assert.Equal(First, card!.Url);
        Assert.Equal("C# Error Code: CS0012", card.Title);
        Assert.Equal("The type is not referenced.", card.Description);
    }

    [Fact]
    public async Task OnlySecondPageFound_LinksIt()
    {
        var (card, failure) = await LookUp(NotFound, Found);

        Assert.Null(failure);
        Assert.Equal(Second, card!.Url);
    }

    [Fact]
    public async Task NeitherPageFound_SaysSo()
    {
        var (card, failure) = await LookUp(NotFound, NotFound);

        Assert.Null(card);
        Assert.Equal("Couldn't find documentation for error code CS0012.", failure);
    }

    [Fact]
    public async Task NoAnswerFromTheSite_SaysSo()
    {
        var (card, failure) = await LookUp(null, null);

        Assert.Null(card);
        Assert.StartsWith("Failed to locate CS0012 error page", failure);
    }

    private static Task<(Embed? Card, string? Failure)> LookUp(string? first, string? second) =>
        ErrorCodeDocs.LookUp(FakeWebClient.With(new() { [First] = first, [Second] = second }), "CS0012",
            DispatchProxy.Create<IUser, FakeUser>());

    /// <summary>Only answers with HTML documents; a null page is a failed request.</summary>
    public class FakeWebClient : DispatchProxy
    {
        private Dictionary<string, string?> _pages = new();

        public static IWebClient With(Dictionary<string, string?> pages)
        {
            var client = Create<IWebClient, FakeWebClient>();
            ((FakeWebClient)(object)client)._pages = pages;
            return client;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.Name != nameof(IWebClient.GetHtmlDocument))
                throw new NotSupportedException(method?.Name);

            HtmlDocument? document = null;
            if (_pages[(string)args![0]!] is { } html)
            {
                document = new HtmlDocument();
                document.LoadHtml(html);
            }
            return Task.FromResult(document);
        }
    }

    /// <summary>A member with only a name and an avatar, which is all the card's footer asks for.</summary>
    public class FakeUser : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method?.ReturnType != typeof(string))
                return null;
            return method.Name.Contains("Avatar") ? "https://example.test/avatar.png" : "someone";
        }
    }
}
