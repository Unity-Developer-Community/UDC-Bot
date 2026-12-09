using DiscordBot.Services.Moderation;
using DiscordBot.Settings;

namespace DiscordBot.Tests.Services;

public class ImageSpamVoiceTests
{
    private static readonly DateTimeOffset PostedAt = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
    private const ulong Poster = 1;
    private const ulong Other = 2;

    private static ImageSpamChatMessage Row(ulong author, double minutesBefore, bool bot = false) =>
        new(author, bot, PostedAt.AddMinutes(-minutesBefore));

    private static bool Quiet(params ImageSpamChatMessage[] rows) => ImageSpamVoice.IsQuiet(rows, Poster, PostedAt, 10);

    [Fact]
    public void NoEarlierMessages_IsQuiet() => Assert.True(Quiet());

    [Fact]
    public void OnlyThePostersMessages_IsQuiet() => Assert.True(Quiet(Row(Poster, 1), Row(Poster, 5)));

    [Fact]
    public void BotWithinWindow_IsQuiet() => Assert.True(Quiet(Row(Other, 2, bot: true)));

    [Fact]
    public void OtherHumanWithinWindow_IsNotQuiet() => Assert.False(Quiet(Row(Poster, 1), Row(Other, 9)));

    [Fact]
    public void OtherHumanJustOutsideWindow_IsQuiet() => Assert.True(Quiet(Row(Other, 10.1)));

    [Fact]
    public void OtherHumanExactlyAtWindowEdge_IsNotQuiet() => Assert.False(Quiet(Row(Other, 10)));

    private static ImageSpamVoiceStep Decide(TimeSpan? delay, bool humans, ImageSpamVoiceSettings? voice = null, ImageSpamEditSettings? edit = null) =>
        ImageSpamVoice.Decide(delay, humans, voice ?? new ImageSpamVoiceSettings(), edit ?? new ImageSpamEditSettings());

    [Fact]
    public void NewPost_EmptyChat_ChecksQuiet() => Assert.Equal(ImageSpamVoiceStep.CheckQuiet, Decide(null, humans: false));

    [Fact]
    public void NewPost_HumansConnected_IsNone() => Assert.Equal(ImageSpamVoiceStep.None, Decide(null, humans: true));

    [Theory]
    [InlineData(5, false, ImageSpamVoiceStep.QuickEdit)]
    [InlineData(60, false, ImageSpamVoiceStep.QuickEdit)]
    [InlineData(61, false, ImageSpamVoiceStep.CheckQuiet)]
    [InlineData(10, true, ImageSpamVoiceStep.QuickEdit)]
    [InlineData(11, true, ImageSpamVoiceStep.None)]
    [InlineData(40, true, ImageSpamVoiceStep.None)]
    public void Edit_UsesTheDelayLimitForTheChatState(int seconds, bool humans, ImageSpamVoiceStep expected) =>
        Assert.Equal(expected, Decide(TimeSpan.FromSeconds(seconds), humans));

    [Fact]
    public void QuickEditSecondsZero_EmptyChatEditFallsToQuietCheck() =>
        Assert.Equal(ImageSpamVoiceStep.CheckQuiet, Decide(TimeSpan.FromSeconds(5), false, edit: new ImageSpamEditSettings { QuickEditSeconds = 0 }));

    [Fact]
    public void ConnectedQuickEditSecondsZero_ConnectedEditIsNone() =>
        Assert.Equal(ImageSpamVoiceStep.None, Decide(TimeSpan.FromSeconds(5), true, new ImageSpamVoiceSettings { ConnectedQuickEditSeconds = 0 }));

    [Fact]
    public void Disabled_IsNone()
    {
        var voice = new ImageSpamVoiceSettings { Enabled = false };
        Assert.Equal(ImageSpamVoiceStep.None, Decide(null, false, voice));
        Assert.Equal(ImageSpamVoiceStep.None, Decide(TimeSpan.FromSeconds(1), false, voice));
    }

    [Fact]
    public void VoiceRules_DescribeThemselves()
    {
        Assert.Equal("images in the chat of an empty, quiet voice channel", new ImageSpamRule(ImageSpamRuleKind.VoiceEmptyQuiet, 0, 0).Description);
        Assert.Equal("images edited into a message in a voice channel's chat", new ImageSpamRule(ImageSpamRuleKind.VoiceQuickEdit, 0, 0, 10).Description);
    }
}
