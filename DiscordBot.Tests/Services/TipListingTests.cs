using System.Reflection;
using Discord;
using DiscordBot.Services.Code.Tips;
using DiscordBot.Services.Code.Tips.Components;
using DiscordBot.Services.Logging;
using DiscordBot.Settings;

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

    [Fact]
    public void Reply_TextTips_AreOneFieldEach_WithoutFiles() =>
        Reply([TextTip("lighting"), TextTip("physics")], (card, files, tips) =>
        {
            Assert.Equal(["lighting", "physics"], card!.Fields.Select(f => f.Name));
            Assert.Empty(files);
            Assert.All(tips, tip => Assert.Equal(1, tip.Requests));
        });

    [Fact]
    public void Reply_ImageTips_AreOnlyTheirFiles() =>
        Reply([ImageTip("a.png"), ImageTip("b.png", "c.png")], (card, files, tips) =>
        {
            Assert.Null(card);
            Assert.Equal(["a.png", "b.png", "c.png"], files.Select(f => f.FileName));
            Assert.All(tips, tip => Assert.Equal(1, tip.Requests));
        });

    [Fact]
    public void Reply_TextAndImageTips_GiveOnlyTheTextAField_AndAttachEveryImage() =>
        Reply([ImageTip("a.png"), TextTip("physics"), ImageTip("b.png")], (card, files, tips) =>
        {
            var field = Assert.Single(card!.Fields);
            Assert.Equal("physics", field.Name);
            Assert.Equal("About physics", field.Value);
            Assert.Equal(["a.png", "b.png"], files.Select(f => f.FileName));
            Assert.All(tips, tip => Assert.Equal(1, tip.Requests));
        });

    [Fact]
    public void Reply_ThatCannotBeBuilt_CountsNoRequest()
    {
        var tips = new[] { TextTip("physics"), new Tip { ImagePaths = ["missing.png"] } };

        Assert.Throws<FileNotFoundException>(() => Reply(tips, (_, _, _) => { }, createImages: false));
        Assert.All(tips, tip => Assert.Equal(0, tip.Requests));
    }

    [Fact]
    public void Reply_ALongTip_GetsItsOwnCard_BetweenTheOthers()
    {
        var text = new string('a', 4000);
        ReplyMessages([TextTip("lighting"), new Tip { Keywords = ["long"], Content = text }, TextTip("physics")], messages =>
        {
            Assert.Equal(["Tip List", "long", "Tip List"], messages.Select(m => m.Card!.Title));
            Assert.Equal(text, messages[1].Card!.Description);
            Assert.Equal("lighting", Assert.Single(messages[0].Card!.Fields).Name);
            Assert.Equal("physics", Assert.Single(messages[2].Card!.Fields).Name);
        });
    }

    [Theory]
    [InlineData(1024, 5, 2)] // 5 x (1024 + 3) and the header fit in 6000 characters
    [InlineData(10, 25, 1)] // 25 fields
    public void Reply_ManyTextTips_StayWithinDiscordsLimits(int length, int inFirst, int inSecond)
    {
        var tips = Enumerable.Range(0, inFirst + inSecond)
            .Select(_ => new Tip { Keywords = ["key"], Content = new string('a', length) }).ToArray();

        ReplyMessages(tips, messages => Assert.Equal([inFirst, inSecond], messages.Select(m => m.Card!.Fields.Length)));
    }

    [Fact]
    public void Reply_MoreThanTenImages_AreSplitOverMessages() =>
        ReplyMessages([TextTip("physics"), ImageTip([.. Enumerable.Range(0, 11).Select(i => $"{i}.png")])], messages =>
        {
            Assert.Equal([10, 1], messages.Select(m => m.Files.Count));
            Assert.NotNull(messages[0].Card);
            Assert.Null(messages[1].Card);
        });

    private static Tip TextTip(string keyword) => new() { Keywords = [keyword], Content = $"About {keyword}" };

    private static Tip ImageTip(params string[] images) => new() { Keywords = ["picture"], ImagePaths = [.. images] };

    /// <summary>For a reply that is one message.</summary>
    private static void Reply(Tip[] tips, Action<Embed?, List<FileAttachment>, Tip[]> check, bool createImages = true) =>
        ReplyMessages(tips, messages =>
        {
            var (card, files) = Assert.Single(messages);
            check(card, files, tips);
        }, createImages);

    /// <summary>What a <see cref="TipService"/> with a temporary tip folder replies for <paramref name="tips"/>.</summary>
    private static void ReplyMessages(Tip[] tips, Action<IReadOnlyList<(Embed? Card, List<FileAttachment> Files)>> check,
        bool createImages = true)
    {
        var root = Directory.CreateTempSubdirectory("tip-reply-").FullName;
        try
        {
            var settings = new BotSettings { ServerRootPath = root };
            settings.UnityHelp.TipImageDirectory = "tips";
            var service = new TipService(settings, DispatchProxy.Create<ILoggingService, SilentLog>(), null!);
            foreach (var image in tips.SelectMany(t => t.ImagePaths))
                if (createImages)
                    File.WriteAllText(service.GetTipPath(image), "image");

            var messages = service.Reply(tips);
            try
            {
                check(messages);
            }
            finally
            {
                foreach (var file in messages.SelectMany(m => m.Files))
                    file.Dispose();
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    public class SilentLog : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? method, object?[]? args) => null;
    }
}
