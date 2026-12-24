using Discord;
using DiscordBot.Services.Moderation;
using DiscordBot.Services.Server;

namespace DiscordBot.Tests.Services;

public class AuditLogCardsTests
{
    private static readonly CardUser User = new(123456789012345678, "Display (aka username)", "https://cdn.discordapp.com/embed/avatars/0.png");
    private static readonly CardChannel Channel = new(987654321098765432, "general");
    private static readonly DateTimeOffset Now = new(2026, 10, 25, 12, 0, 0, TimeSpan.Zero);

    /// <summary>All text Discord counts toward the 4000-character message limit.</summary>
    internal static IEnumerable<string> AllText(IEnumerable<IMessageComponent> components)
    {
        foreach (var component in components)
        {
            switch (component)
            {
                case TextDisplayComponent text:
                    yield return text.Content;
                    break;
                case ContainerComponent container:
                    foreach (var t in AllText(container.Components)) yield return t;
                    break;
                case SectionComponent section:
                    foreach (var t in AllText(section.Components)) yield return t;
                    break;
            }
        }
    }

    internal static string Text(MessageComponent message) => string.Join("\n", AllText(message.Components));

    [Fact]
    public void Fit_ShortText_Unchanged()
    {
        Assert.Equal("hello", AuditCard.Fit("hello", 10));
    }

    [Fact]
    public void Fit_LongText_CutWithMarker()
    {
        var result = AuditCard.Fit(new string('a', 500), 100);
        Assert.Equal(100, result.Length);
        Assert.EndsWith(AuditCard.TruncatedMarker, result);
    }

    [Fact]
    public void Fit_MaxSmallerThanMarker_Empty()
    {
        Assert.Equal(string.Empty, AuditCard.Fit(new string('a', 500), 5));
    }

    [Fact]
    public void Fit_DoesNotSplitSurrogatePair()
    {
        var text = new string('a', 9) + "😀😀😀😀😀😀😀😀😀😀";
        var result = AuditCard.Fit(text, 10, "…");
        Assert.False(char.IsHighSurrogate(result[^2]));
        Assert.True(result.Length <= 10);
    }

    [Fact]
    public void FitLines_AllFit_JoinedUnchanged()
    {
        Assert.Equal("a\nb\nc", AuditCard.FitLines(["a", "b", "c"], 100));
    }

    [Fact]
    public void FitLines_Overflow_KeepsWholeLinesAndNotesRest()
    {
        var lines = Enumerable.Range(0, 50).Select(i => $"line {i} " + new string('x', 40)).ToList();
        var result = AuditCard.FitLines(lines, 300);
        Assert.True(result.Length <= 300);
        Assert.StartsWith("line 0 ", result);
        Assert.Contains("more lines not shown", result);
    }

    [Fact]
    public void FitLines_FirstLineTooLong_ShowsPartOfIt()
    {
        var result = AuditCard.FitLines([new string('x', 1000), "second"], 200);
        Assert.True(result.Length <= 200);
        Assert.StartsWith("xxx", result);
        Assert.Contains("1 more line not shown", result);
    }

    [Fact]
    public void DeletedMessageCard_MaximalInput_StaysWithinLimitAndKeepsIdentity()
    {
        var message = new AuditLogCards.DeletedMessage(
            User with { Name = new string('n', 300), Note = "no longer in the server" },
            Channel with { Name = new string('c', 100), ParentName = "forum", Kind = "forum post" },
            111111111111111111,
            Now.AddMinutes(-5),
            string.Join('\n', Enumerable.Repeat(new string('z', 99), 60)),
            Enumerable.Range(0, 10).Select(i => new CardAttachment(new string('f', 200) + i + ".png", 5_000_000)).ToList(),
            ["sticker one", "sticker two", "sticker three"],
            "https://discord.com/channels/1/2/3");

        var card = AuditLogCards.DeletedMessageCard(message, Now);
        var text = Text(card);

        Assert.True(text.Length <= AuditCard.DiscordTextLimit, $"Card text was {text.Length} chars");
        Assert.Contains("User ID: `123456789012345678`", text);
        Assert.Contains("<@123456789012345678>", text);
        Assert.Contains("(truncated)", text);
        Assert.Contains("Message ID: 111111111111111111", text);
    }

    [Fact]
    public void DeletedMessageCard_ForwardWithoutText_ShowsForwardedContent()
    {
        var message = new AuditLogCards.DeletedMessage(User, Channel, 1, Now, "", [], [], ForwardedContent: "free nitro here");
        var text = Text(AuditLogCards.DeletedMessageCard(message, Now));
        Assert.Contains("Forwarded message", text);
        Assert.Contains("> free nitro here", text);
    }

    [Fact]
    public void Cards_WithoutMessageContentIntent_SayTheContentIsNotAvailable()
    {
        var message = new AuditLogCards.DeletedMessage(User, Channel, 1, Now, "", [], [], ContentAvailable: false);
        var deleted = Text(AuditLogCards.DeletedMessageCard(message, Now));
        var bulk = Text(AuditLogCards.BulkDeletedCard(Channel, [new AuditLogCards.BulkDeletedMessage(User, "", 0)], 0, Now, contentAvailable: false));

        Assert.Contains("content not available", deleted);
        Assert.Contains("content not available", bulk);
        Assert.DoesNotContain("no text", deleted + bulk);
    }

    [Fact]
    public void DeletedMessageCard_WithoutMessageContentIntent_StillShowsAMessageThatMentionedTheBot()
    {
        var message = new AuditLogCards.DeletedMessage(User, Channel, 1, Now, "@UDC-Bot hello", [], [], ContentAvailable: false);
        Assert.Contains("> @UDC-Bot hello", Text(AuditLogCards.DeletedMessageCard(message, Now)));
    }

    [Fact]
    public void UncachedDeletedMessageCard_Builds()
    {
        var text = Text(AuditLogCards.UncachedDeletedMessageCard(1234567890123, new CardChannel(5, null), Now));
        Assert.Contains("Message ID: 1234567890123", text);
        Assert.Contains("<#5>", text);
    }

    [Fact]
    public void BulkDeletedCard_ManyLongMessages_StaysWithinLimit()
    {
        var authors = Enumerable.Range(1, 5).Select(i => User with { Id = (ulong)i, Name = $"user{i}" }).ToList();
        var messages = Enumerable.Range(0, 100)
            .Select(i => new AuditLogCards.BulkDeletedMessage(authors[i % 5], new string('m', 2000), i % 3))
            .ToList();

        var text = Text(AuditLogCards.BulkDeletedCard(Channel, messages, 7, Now));

        Assert.True(text.Length <= AuditCard.DiscordTextLimit, $"Card text was {text.Length} chars");
        Assert.Contains("107 messages deleted at once (7 not cached", text);
        Assert.Contains("more lines not shown", text);
        Assert.Contains("**user1** <@1> `1` · 20 messages", text);
    }

    [Fact]
    public void EditedMessageCard_LongVersions_StaysWithinLimitAndShowsBoth()
    {
        var edit = new AuditLogCards.EditedMessage(User, Channel, 42, "https://discord.com/channels/1/2/42", Now.AddHours(-1), Now,
            new string('b', 4000), new string('a', 4000),
            Enumerable.Range(0, 10).Select(i => new CardAttachment(new string('r', 150) + i, 1024, (ulong)i)).ToList(), []);

        var text = Text(AuditLogCards.EditedMessageCard(edit));

        Assert.True(text.Length <= AuditCard.DiscordTextLimit, $"Card text was {text.Length} chars");
        Assert.Contains("**Before**", text);
        Assert.Contains("**After**", text);
        Assert.Contains("[Jump to message](https://discord.com/channels/1/2/42)", text);
    }

    [Fact]
    public void EditedMessageCard_Uncached_ShowsAfterOnly()
    {
        var edit = new AuditLogCards.EditedMessage(User, Channel, 42, "https://x", Now, Now, null, "now this", [], []);
        var text = Text(AuditLogCards.EditedMessageCard(edit));
        Assert.Contains("previous version not cached", text);
        Assert.DoesNotContain("**Before**", text);
        Assert.Contains("> now this", text);
    }

    [Fact]
    public void DeletedThreadCard_Cached_ShowsOwnerTagsAndStarter()
    {
        var thread = new AuditLogCards.DeletedThread(
            1234567890123456789, "Help with shaders", true, new CardChannel(5, "unity-help"),
            User, User.Id, ["Shaders", "URP"], 12, "My shader is pink", [new CardAttachment("pink.png", 2048)],
            User with { Id = 99, Name = "Mod" }, true);

        var text = Text(AuditLogCards.DeletedThreadCard(thread, Now));

        Assert.Contains("Forum post deleted", text);
        Assert.Contains("Owner: <@123456789012345678>", text);
        Assert.Contains("`Shaders`, `URP`", text);
        Assert.Contains("Deleted by: <@99>", text);
        Assert.Contains("> My shader is pink", text);
        Assert.Contains("12 messages", text);
    }

    [Fact]
    public void DeletedThreadCard_UncachedNoAudit_Builds()
    {
        var thread = new AuditLogCards.DeletedThread(77, null, false, null, null, null, [], null, null, [], null, false);
        var text = Text(AuditLogCards.DeletedThreadCard(thread, Now));
        Assert.Contains("Thread deleted", text);
        Assert.Contains("Thread ID: 77", text);
        Assert.Contains("not have this thread cached", text);
    }

    [Fact]
    public void ImageSpamReportCard_ShowsActionsAndCopiedImage()
    {
        var report = new AuditLogCards.ImageSpamReport(
            User, "exactly 1 image in 4 channels", 15,
            [
                new AuditLogCards.SpamMessage(10, 1001, "free nitro https://scam.example", ["1.png", "2.png", "3.png", "4.png"]),
                new AuditLogCards.SpamMessage(20, 1002, new string('x', 5000), ["1.png", "2.png", "3.png", "4.png"]),
            ],
            2, [], "✅ 24 hours", ["attachment://spam.jpg"], "Showing 1 of 4 images, picked at random and resized.");

        var card = AuditLogCards.ImageSpamReportCard(report, Now);
        var text = Text(card);

        Assert.True(text.Length <= AuditCard.DiscordTextLimit, $"Card text was {text.Length} chars");
        Assert.Contains("User ID: `123456789012345678`", text);
        Assert.Contains("Posted 2 messages within 15 minutes: exactly 1 image in 4 channels.", text);
        Assert.Contains("**Timeout:** ✅ 24 hours", text);
        Assert.Contains("**Deleted:** 2 of 2 messages", text);
        Assert.Contains("<#10>", text);
        Assert.Contains("Message IDs: 1001, 1002", text);
        Assert.Contains("One image from the last message", text);
        Assert.Contains("Showing 1 of 4 images", text);

        var gallery = Assert.Single(card.Components.OfType<ContainerComponent>().Single().Components.OfType<MediaGalleryComponent>());
        Assert.Single(gallery.Items);
        Assert.Contains("remove the timeout from the member's profile", text);
        Assert.DoesNotContain("False positive button", text);
    }

    [Fact]
    public void ImageSpamReportCard_WithAnAlert_PointsToTheProfileThenTheAlert()
    {
        var report = new AuditLogCards.ImageSpamReport(
            User, "rule", 15, [new AuditLogCards.SpamMessage(10, 1001, "", ["1.png"])], 1, [], "✅ 24 hours", [], null, AlertPosted: true);

        var text = Text(AuditLogCards.ImageSpamReportCard(report, Now));

        Assert.Contains("remove the timeout from the member's profile, then mark it on the AutoMod alert", text);
        Assert.DoesNotContain("button removes", text);
    }

    [Fact]
    public void ImageSpamReportCard_MarksEditedInImagesAndSaysMessageForOne()
    {
        var report = new AuditLogCards.ImageSpamReport(
            User, "images edited into a short message within 60 seconds of posting it", 15,
            [new AuditLogCards.SpamMessage(10, 1001, "hi", ["1.png"], AddedByEdit: true)], 1, [], "✅ 24 hours", [], null);

        var text = Text(AuditLogCards.ImageSpamReportCard(report, Now));

        Assert.Contains("Posted 1 message within 15 minutes: images edited into a short message within 60 seconds of posting it.", text);
        Assert.Contains("`1.png` · ✏️ added by edit", text);
    }

    [Fact]
    public void ImageSpamReportCard_WithoutEdits_HasNoMarker()
    {
        var report = new AuditLogCards.ImageSpamReport(
            User, "rule", 15, [new AuditLogCards.SpamMessage(10, 1001, "", ["1.png"])], 1, [], "✅ 24 hours", [], null);

        Assert.DoesNotContain("added by edit", Text(AuditLogCards.ImageSpamReportCard(report, Now)));
    }

    [Fact]
    public void ImageSpamAlertCard_SaysMessageForOne()
    {
        var alert = new AuditLogCards.ImageSpamAlert(User, null, Now.AddDays(-1), "rule", 1, 15, "✅ 24 hours", null, ["**Message history**"]);

        Assert.Contains("Posted 1 message within 15 minutes: rule.", Text(AuditLogCards.ImageSpamAlertCard(alert)));
    }

    [Fact]
    public void ImageSpamAlertCard_ShowsHistoryReportLinkAndThreeButtons()
    {
        var alert = new AuditLogCards.ImageSpamAlert(
            User, Now.AddDays(-2), Now.AddDays(-90), "exactly 1 image in 4 channels", 4, 15, "✅ 24 hours",
            "https://discord.com/channels/1/2/3",
            ["**Message history**", "No earlier messages"]);

        var card = AuditLogCards.ImageSpamAlertCard(alert);
        var text = Text(card);

        Assert.True(text.Length <= AuditCard.DiscordTextLimit);
        Assert.Contains("Image spam guard triggered", text);
        Assert.Contains($"Joined <t:{Now.AddDays(-2).ToUnixTimeSeconds()}:R>", text);
        Assert.Contains($"Account created <t:{Now.AddDays(-90).ToUnixTimeSeconds()}:R>", text);
        Assert.Contains("Posted 4 messages within 15 minutes: exactly 1 image in 4 channels.", text);
        Assert.Contains("**Timeout:** ✅ 24 hours", text);
        Assert.Contains("[See full report](https://discord.com/channels/1/2/3)", text);
        Assert.Contains("No earlier messages", text);

        var container = card.Components.OfType<ContainerComponent>().Single();
        var buttons = container.Components.OfType<ActionRowComponent>().Single().Components.OfType<ButtonComponent>().ToList();
        Assert.Equal(
            [("Ignored", "imgspam:ignore:123456789012345678", ButtonStyle.Secondary),
             ("Banned", "imgspam:ban:123456789012345678", ButtonStyle.Danger),
             ("Unmuted (false positive)", "imgspam:unmute:123456789012345678", ButtonStyle.Success)],
            buttons.Select(b => (b.Label, b.CustomId, b.Style)));
    }

    [Fact]
    public void ImageSpamAlertCard_WithoutReportOrJoinDate_OmitsThem()
    {
        var alert = new AuditLogCards.ImageSpamAlert(User, null, Now.AddDays(-1), "rule", 4, 15, "❌ not timed out", null, ["**Message history**"]);

        var text = Text(AuditLogCards.ImageSpamAlertCard(alert));

        Assert.DoesNotContain("See full report", text);
        Assert.DoesNotContain("Joined", text);
        Assert.Contains("Account created", text);
    }
}
