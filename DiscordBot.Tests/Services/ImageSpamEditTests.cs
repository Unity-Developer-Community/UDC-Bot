using DiscordBot.Services.Moderation;
using DiscordBot.Settings;

namespace DiscordBot.Tests.Services;

public class ImageSpamEditTests
{
    private static readonly DateTimeOffset Posted = new(2026, 10, 25, 12, 0, 0, TimeSpan.Zero);
    private static readonly ImageSpamEditSettings Defaults = new();

    private static AttachmentShape Png(string name) => new(name, "image/png");

    private static ImageSpamMessageState State(string text, params (ulong Id, AttachmentShape Shape)[] attachments) =>
        new(attachments.Select(a => a.Id).ToList(), attachments.Select(a => a.Shape).ToList(), text);

    private static ImageSpamEditKind Classify(ImageSpamMessageState before, ImageSpamMessageState after, int secondsLater = 10,
        ImageSpamEditSettings? settings = null) =>
        ImageSpamEdit.Classify(before, after, Posted, Posted.AddSeconds(secondsLater), settings ?? Defaults);

    [Fact]
    public void NoAttachmentChange_IsNone()
    {
        var state = State("hi", (1, Png("a.png")));

        Assert.Equal(ImageSpamEditKind.None, Classify(state, state with { Text = "hi there" }));
    }

    [Fact]
    public void UnfurlOnly_IsNone()
    {
        // A link unfurling into an embed changes no attachments.
        Assert.Equal(ImageSpamEditKind.None, Classify(State("look https://example.com"), State("look https://example.com")));
    }

    [Fact]
    public void NoEditTimestamp_IsNone()
    {
        Assert.Equal(ImageSpamEditKind.None,
            ImageSpamEdit.Classify(State("hi"), State("hi", (1, Png("a.png"))), Posted, null, Defaults));
    }

    [Fact]
    public void NonImageFileAdded_IsNone()
    {
        var after = State("hi", (1, new AttachmentShape("notes.pdf", "application/pdf")));

        Assert.Equal(ImageSpamEditKind.None, Classify(State("hi"), after));
    }

    [Fact]
    public void ImageAddedWithAFileAlongside_IsNone()
    {
        var after = State("hi", (1, Png("a.png")), (2, new AttachmentShape("notes.pdf", "application/pdf")));

        Assert.Equal(ImageSpamEditKind.None, Classify(State("hi"), after));
    }

    [Fact]
    public void ImagesAddedLate_IsAHit()
    {
        Assert.Equal(ImageSpamEditKind.Hit, Classify(State("hi"), State("hi", (1, Png("a.png"))), secondsLater: 61));
    }

    [Fact]
    public void QuickEditOfAShortMessage_IsQuickEdit()
    {
        Assert.Equal(ImageSpamEditKind.QuickEdit, Classify(State("hi"), State("hi", (1, Png("a.png")), (2, Png("b.png")))));
    }

    [Fact]
    public void QuickEditAtTheLimit_IsQuickEdit()
    {
        Assert.Equal(ImageSpamEditKind.QuickEdit, Classify(State("hi"), State("hi", (1, Png("a.png"))), secondsLater: 60));
    }

    [Fact]
    public void QuickEditThatShrinksTheText_IsQuickEdit()
    {
        Assert.Equal(ImageSpamEditKind.QuickEdit, Classify(State("  hello  "), State("", (1, Png("a.png")))));
    }

    [Fact]
    public void QuickEditThatAddsText_IsAHit()
    {
        Assert.Equal(ImageSpamEditKind.Hit, Classify(State("hi"), State("hi, see these", (1, Png("a.png")))));
    }

    [Fact]
    public void QuickEditOfALongMessage_IsAHit()
    {
        var text = new string('x', Defaults.MaxOriginalTextLength);

        Assert.Equal(ImageSpamEditKind.Hit, Classify(State(text), State(text, (1, Png("a.png")))));
    }

    [Fact]
    public void QuickEditSecondsZero_TurnsOffOnlyTheImmediateTrigger()
    {
        var settings = new ImageSpamEditSettings { QuickEditSeconds = 0 };

        Assert.Equal(ImageSpamEditKind.Hit, Classify(State("hi"), State("hi", (1, Png("a.png"))), settings: settings));
    }

    [Fact]
    public void Disabled_IsNone()
    {
        var settings = new ImageSpamEditSettings { Enabled = false };

        Assert.Equal(ImageSpamEditKind.None, Classify(State("hi"), State("hi", (1, Png("a.png"))), settings: settings));
    }

    [Fact]
    public void BeforeWithImagesThatGainsMore_IsAHitNotQuick()
    {
        var before = State("hi", (1, Png("a.png")));
        var after = State("hi", (1, Png("a.png")), (2, Png("b.png")));

        Assert.Equal(ImageSpamEditKind.Hit, Classify(before, after));
    }
}
