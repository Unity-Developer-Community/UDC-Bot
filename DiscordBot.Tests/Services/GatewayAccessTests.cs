using System.Net.WebSockets;
using Discord;
using Discord.Net;
using DiscordBot.Services;
using DiscordBot.Settings;

namespace DiscordBot.Tests.Services;

public class GatewayAccessTests
{
    // All the bot asks for without the privileged intents. DMs are not among them.
    private const GatewayIntents Base = GatewayIntents.Guilds | GatewayIntents.GuildMessages | GatewayIntents.GuildVoiceStates;

    private static readonly GatewayAccess Full = new(IntentState.On, IntentState.On);

    [Fact]
    public void From_DefaultSettings_RequestsBoth()
    {
        var access = GatewayAccess.From(new BotSettings().PrivilegedIntents);

        Assert.Equal(Base | GatewayIntents.MessageContent | GatewayIntents.GuildMembers, access.Intents);
        Assert.Empty(access.MissingIntentLines());
    }

    [Theory]
    [InlineData(false, true, GatewayIntents.GuildMembers)]
    [InlineData(true, false, GatewayIntents.MessageContent)]
    [InlineData(false, false, GatewayIntents.None)]
    public void From_Settings_RequestsOnlyWhatIsOn(bool content, bool members, GatewayIntents expected)
    {
        var access = GatewayAccess.From(new PrivilegedIntentSettings { MessageContent = content, GuildMembers = members });

        // Slash commands, the casino, XP and the spam guard's voice check need the base ones whatever happens to the others.
        Assert.Equal(Base | expected, access.Intents);
    }

    [Theory]
    [InlineData(ApplicationFlags.GatewayMessageContentLimited)]
    [InlineData(ApplicationFlags.GatewayMessageContent)]
    public void AfterRefusal_DropsOnlyWhatTheAppLacks(ApplicationFlags flags)
    {
        var access = Full.AfterRefusal(flags);

        Assert.True(access.MessageContent);
        Assert.Equal(IntentState.RefusedByDiscord, access.GuildMembersState);
    }

    [Fact]
    public void AfterRefusal_UnknownFlags_DropsBoth() => Assert.False(Full.AfterRefusal(null).AnyPrivileged);

    [Fact]
    public void AfterRefusal_FlagsDoNotExplainIt_DropsBoth()
    {
        var access = Full.AfterRefusal(ApplicationFlags.GatewayMessageContentLimited | ApplicationFlags.GatewayGuildMembersLimited);
        Assert.False(access.AnyPrivileged);
    }

    [Fact]
    public void AfterRefusal_KeepsTheReasonOfAnIntentTurnedOffInSettings()
    {
        var access = new GatewayAccess(IntentState.OffInSettings, IntentState.On).AfterRefusal(null);

        Assert.Equal(IntentState.OffInSettings, access.MessageContentState);
        Assert.Equal(IntentState.RefusedByDiscord, access.GuildMembersState);
    }

    [Fact]
    public void IsIntentRefusal_FindsTheCloseCodeInsideDiscordNetsWrapper()
    {
        static Exception Wrapped(int code) =>
            new WebSocketException(WebSocketError.ConnectionClosedPrematurely, "closed", new WebSocketClosedException(code, "reason"));

        Assert.True(GatewayAccess.IsIntentRefusal(Wrapped(4014)));
        Assert.False(GatewayAccess.IsIntentRefusal(Wrapped(4006)));
        Assert.False(GatewayAccess.IsIntentRefusal(new OperationCanceledException()));
        Assert.False(GatewayAccess.IsIntentRefusal(null));
    }

    [Fact]
    public void MissingIntentLines_SayWhichAndWhy()
    {
        var lines = new GatewayAccess(IntentState.RefusedByDiscord, IntentState.OffInSettings).MissingIntentLines();

        Assert.Equal(2, lines.Count);
        Assert.Contains("Message Content is off (Discord refused it", lines[0]);
        Assert.Contains("`PrivilegedIntents.GuildMembers` is false", lines[1]);
    }
}
