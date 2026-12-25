using Discord;
using DiscordBot.Services.Moderation;
using DiscordBot.Services.Server;

namespace DiscordBot.Tests.Services;

public class ImageSpamAlertTests
{
    private static readonly CardUser User = new(123456789012345678, "Spammer", "https://cdn.discordapp.com/embed/avatars/0.png");
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    private static MessageComponent Alert() => AuditLogCards.ImageSpamAlertCard(new AuditLogCards.ImageSpamAlert(
        User, Now.AddDays(-2), Now.AddDays(-90), "exactly 1 image in 4 channels", 4, 15, "✅ 24 hours",
        "https://discord.com/channels/1/2/3", ["**Message history**", "~12 messages"]));

    private static int ActionRows(IEnumerable<IMessageComponent> components) =>
        components.Sum(c => c switch
        {
            ActionRowComponent => 1,
            ContainerComponent container => ActionRows(container.Components),
            SectionComponent section => ActionRows(section.Components),
            _ => 0,
        });

    [Theory]
    [InlineData(ImageSpamAlertAction.Ban, "🔨 Marked banned by <@42>")]
    [InlineData(ImageSpamAlertAction.Unmute, "✅ Marked false positive (unmuted) by <@42>")]
    [InlineData(ImageSpamAlertAction.Ignore, "👀 Marked ignored by <@42>")]
    public void ClosedLine_NamesWhoDidWhat(ImageSpamAlertAction action, string expected)
    {
        var line = AuditLogCards.ImageSpamClosedLine(action, 42, Now);

        Assert.Equal($"-# {expected} · <t:{Now.ToUnixTimeSeconds()}:f>", line);
    }

    [Fact]
    public void ClosedCard_DropsEveryActionRowAndAppendsTheOutcome()
    {
        var alert = Alert();
        Assert.Equal(1, ActionRows(alert.Components));

        var closed = AuditLogCards.ImageSpamClosedCard(alert.Components, "-# 🔨 Ban by <@42> · banned · now");

        Assert.Equal(0, ActionRows(closed.Components));
        var text = AuditLogCardsTests.Text(closed);
        Assert.Contains("Image spam guard triggered", text);
        Assert.Contains("~12 messages", text);
        Assert.Contains("[See full report](https://discord.com/channels/1/2/3)", text);
        Assert.EndsWith("-# 🔨 Ban by <@42> · banned · now", text);
        var container = Assert.Single(closed.Components.OfType<ContainerComponent>());
        Assert.Equal(AuditLogCards.SpamGuardColor.RawValue, container.AccentColor?.RawValue);
        Assert.Single(container.Components.OfType<SectionComponent>());
    }

    [Theory]
    [InlineData(4)]
    [InlineData(1)]
    [InlineData(0)]
    public void ClosedCard_KeepsTheAlertButNoQuotedMessage(int quoted)
    {
        var messages = Enumerable.Range(1, quoted)
            .Select(i => new HistoryMessage(10, (ulong)i, Now.AddDays(-i), $"quoted text {i}"))
            .ToList();
        var history = ImageSpamHistory.Lines(new HistorySearch(12, messages), Now, 555);
        var alert = AuditLogCards.ImageSpamAlertCard(new AuditLogCards.ImageSpamAlert(
            User, Now.AddDays(-2), Now.AddDays(-90), "exactly 1 image in 4 channels", 4, 15, "✅ 24 hours",
            "https://discord.com/channels/1/2/3", history));
        Assert.Equal(quoted > 0, AuditLogCardsTests.Text(alert).Contains("quoted text"));

        var closed = AuditLogCards.ImageSpamClosedCard(alert.Components, "-# done");

        var text = AuditLogCardsTests.Text(closed);
        Assert.DoesNotContain("quoted text", text);
        Assert.DoesNotContain(ImageSpamHistory.QuotePrefix, text);
        Assert.DoesNotContain("/channels/555/", text);
        var kept = new[]
        {
            "<@123456789012345678>", "Joined <t:", "exactly 1 image in 4 channels", "**Timeout:** ✅ 24 hours",
            "[See full report](https://discord.com/channels/1/2/3)", "**Message history**", "~12 earlier messages",
        };
        Assert.All(kept, part => Assert.Contains(part, text));
        Assert.Equal(quoted > 0, text.Contains("Last post: <t:"));
        Assert.EndsWith("-# done", text);
    }

    [Fact]
    public void ClosedCard_FromAnAlreadyClosedCard_HasNoButtonsToHandle()
    {
        var alert = Alert();
        var closed = AuditLogCards.ImageSpamClosedCard(alert.Components, "-# done");

        Assert.True(ImageSpamAlertService.HasAlertButtons(alert.Components));
        Assert.False(ImageSpamAlertService.HasAlertButtons(closed.Components));
    }

    [Theory]
    [InlineData("imgspam:ignore:42", ImageSpamAlertAction.Ignore)]
    [InlineData("imgspam:ban:42", ImageSpamAlertAction.Ban)]
    [InlineData("imgspam:unmute:42", ImageSpamAlertAction.Unmute)]
    public void TryParse_StillReadsTheCustomIdsOfCardsPostedBefore(string customId, ImageSpamAlertAction expected)
    {
        Assert.True(ImageSpamAlertIds.TryParse(customId, out var action, out var userId));
        Assert.Equal(expected, action);
        Assert.Equal(42UL, userId);
        Assert.Equal(customId, ImageSpamAlertIds.Build(action, userId));
    }

    [Theory]
    [InlineData("imgspam:kick:42")]
    [InlineData("imgspam:ban:0")]
    [InlineData("imgspam:ban")]
    [InlineData(null)]
    public void TryParse_RejectsUnknownIds(string? customId) =>
        Assert.False(ImageSpamAlertIds.TryParse(customId, out _, out _));

    [Fact]
    public void MayAct_NeedsAdministratorOrTheModeratorRole()
    {
        Assert.True(ImageSpamAlertService.MayAct(true, [], 0));
        Assert.True(ImageSpamAlertService.MayAct(false, [1, 7], 7));
        Assert.False(ImageSpamAlertService.MayAct(false, [1, 2], 7));
        Assert.False(ImageSpamAlertService.MayAct(false, [0], 0));
    }

    [Fact]
    public void Claims_AnAlertIsInProgressUntilHandledAndThenStaysHandled()
    {
        var claims = new AlertClaims();

        Assert.Equal(AlertClaim.Claimed, claims.TryClaim(7));
        Assert.Equal(AlertClaim.InProgress, claims.TryClaim(7));
        Assert.Equal(AlertClaim.Claimed, claims.TryClaim(8));

        claims.MarkHandled(7);

        Assert.Equal(AlertClaim.Handled, claims.TryClaim(7));
    }

    [Fact]
    public void Claims_AFailedActionFreesTheAlertForAnotherTry()
    {
        var claims = new AlertClaims();
        claims.TryClaim(7);

        claims.Release(7);

        Assert.Equal(AlertClaim.Claimed, claims.TryClaim(7));
    }
}
