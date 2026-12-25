using System.Reflection;
using Discord;
using DiscordBot.Services.Server;

namespace DiscordBot.Tests.Services;

public class ReminderServiceTests
{
    private static readonly DateTime Now = new(2026, 1, 1, 12, 0, 0);

    [Fact]
    public void IsTooFarAway_Exactly366Days_IsAllowed()
    {
        Assert.False(ReminderService.IsTooFarAway(Now.AddDays(366), Now));
    }

    [Fact]
    public void IsTooFarAway_JustOver366Days_IsRefused()
    {
        Assert.True(ReminderService.IsTooFarAway(Now.AddDays(366).AddSeconds(1), Now));
    }

    [Fact]
    public void IsTooFarAway_OneHour_IsAllowed()
    {
        Assert.False(ReminderService.IsTooFarAway(Now.AddHours(1), Now));
    }

    [Fact]
    public void PendingLine_NoReminders()
    {
        Assert.Equal("No pending reminders.", ReminderService.PendingLine([]));
    }

    [Fact]
    public void PendingLine_ShowsCountAndSoonest()
    {
        var soonest = Now.AddHours(1);
        var line = ReminderService.PendingLine([new ReminderItem { When = Now.AddDays(2) }, new ReminderItem { When = soonest }]);
        Assert.Equal($"2 pending, next due {AuditLogCards.Timestamp(new DateTimeOffset(soonest), 'R')}.", line);
    }

    [Theory]
    [InlineData(-1, 0, ReminderRefusal.NotInTheFuture)]
    [InlineData(28, 0, ReminderRefusal.TooSoon)]
    [InlineData(29, 0, ReminderRefusal.None)]
    [InlineData(366 * 24 * 3600, 0, ReminderRefusal.None)]
    [InlineData(366 * 24 * 3600 + 1, 0, ReminderRefusal.TooFar)]
    [InlineData(3600, 9, ReminderRefusal.None)]
    [InlineData(3600, 10, ReminderRefusal.TooMany)]
    public void Check_KeepsTheLimits(int secondsAhead, int pending, ReminderRefusal expected) =>
        Assert.Equal(expected, ReminderService.Check(Now.AddSeconds(secondsAhead), Now, pending));

    // The time as a member types it, read and checked as the commands do.
    [Theory]
    [InlineData("1 year", ReminderRefusal.None)]
    [InlineData("12 months", ReminderRefusal.None)]
    [InlineData("366 days", ReminderRefusal.None)]
    [InlineData("367 days", ReminderRefusal.TooFar)]
    [InlineData("99999999999 days", ReminderRefusal.NotInTheFuture)]
    [InlineData("999999999 weeks", ReminderRefusal.NotInTheFuture)]
    // 365 times this wraps round an int to 114 days.
    [InlineData("11767034 years", ReminderRefusal.NotInTheFuture)]
    // A length of time that fits, but ends after the year 9999.
    [InlineData("10000 years", ReminderRefusal.NotInTheFuture)]
    public void Check_OfATypedTime(string time, ReminderRefusal expected) =>
        Assert.Equal(expected,
            ReminderService.Check(global::DiscordBot.Utils.Utils.ParseTimeFromString(time), DateTime.Now, 0));

    [Fact]
    public void CleanMessage_CutsTo100_AndNamesAnEmptyOne()
    {
        Assert.Equal(100, ReminderService.CleanMessage(new string('a', 101)).Length);
        Assert.Equal("No message specified", ReminderService.CleanMessage(""));
    }

    [Theory]
    [InlineData("hi @everyone", true)]
    [InlineData("@here now", true)]
    [InlineData("ping <@&123>", true)]
    [InlineData("ask <@123> at 5", false)]
    public void MentionsGroup_FindsRolesAndEveryone(string text, bool expected) =>
        Assert.Equal(expected, ReminderService.MentionsGroup(text));

    [Fact]
    public void NameUserMentions_NamesKnownUsers_AndRemovesTheRest() =>
        Assert.Equal("ask **Ann** and ", ReminderService.NameUserMentions("ask <@!1> and <@2>", id => id == 1 ? "Ann" : null));

    // /remind add keeps the ID of the bot's reply, which the bot also reacts to: the owner is the one stored.
    [Fact]
    public void DueText_PingsTheStoredOwner_AndTheOthersWhoReacted()
    {
        var reminder = new ReminderItem { UserId = 1, MessageId = 50, Message = "tea" };

        var text = ReminderService.DueText(reminder, [User(99, bot: true), User(1), User(2)]);

        Assert.Equal($"Reminding <@1>: \"tea\"\n(<@2> also signed on {ReminderService.BotResponseEmoji})", text);
        Assert.Equal("Reminding <@1>: \"tea\"", ReminderService.DueText(reminder, [User(99, bot: true), User(1)]));
    }

    private static IUser User(ulong id, bool bot = false)
    {
        var user = DispatchProxy.Create<IUser, FakeUser>();
        ((FakeUser)(object)user).Set(id, bot);
        return user;
    }

    /// <summary>A Discord user that only knows its ID and whether it is a bot.</summary>
    public class FakeUser : DispatchProxy
    {
        private ulong _id;
        private bool _bot;

        public void Set(ulong id, bool bot) => (_id, _bot) = (id, bot);

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method?.Name switch
        {
            "get_Id" => _id,
            "get_IsBot" => _bot,
            "get_Mention" => $"<@{_id}>",
            _ => throw new NotSupportedException(method?.Name),
        };
    }
}
