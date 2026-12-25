using DiscordBot.Services.Code.Tips;
using DiscordBot.Services.Code.Tips.Components;

namespace DiscordBot.Tests.Services;

public class TipListingTests
{
    private static List<Tip> Tips(int count) => Enumerable.Range(1, count)
        .Select(i => new Tip { Id = (ulong)i, Keywords = [$"key{i:000}"] })
        .ToList();

    [Theory]
    [InlineData(0, "No tips for the keywords provided were found.")]
    [InlineData(20, "Total of 20 tips found for the keywords provided; refine your search.")]
    public void Search_RefusesNoneAndTooMany(int count, string refusal) =>
        Assert.Equal(refusal, TipService.Listing(Tips(count), searched: true).Refusal);

    [Fact]
    public void FewTips_AreListedTenToAnEmbed_WithOneTitle()
    {
        var pages = TipService.Listing(Tips(19), searched: true).Pages;

        Assert.Equal([10, 9], pages.Select(p => p.Embed!.Fields.Length));
        Assert.Equal(["List of Tips", null], pages.Select(p => p.Embed!.Title));
    }

    [Fact]
    public void ManyTips_WithoutSearch_AreShownAsKeywords()
    {
        var pages = TipService.Listing(Tips(160), searched: false).Pages;

        Assert.Equal("Total of 160 tips found, add one or more keywords to narrow the search.", pages[0].Text);
        Assert.Equal([140, 20], pages.Skip(1).Select(p => p.Text!.Count(c => c == ',') + 1));
        Assert.StartsWith("Keywords: `key001`, `key002`", pages[1].Text);
    }
}
