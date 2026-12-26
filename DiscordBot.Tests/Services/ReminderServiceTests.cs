using System.Reflection;
using Discord;
using Discord.WebSocket;
using DiscordBot.Services;
using DiscordBot.Services.Logging;
using DiscordBot.Services.Server;
using DiscordBot.Settings;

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

    [Theory]
    [InlineData(true, false, "channel")]
    [InlineData(false, false, "channel,dm")]
    [InlineData(null, false, "channel,dm")]
    [InlineData(false, true, "channel,dm,bot commands")]
    [InlineData(null, true, "channel,dm,bot commands")]
    public async Task Deliver_TakesTheFirstPlaceThatWorks(bool? channel, bool dmFails, string tried)
    {
        var sent = await DeliverAsync(channel, dmFails);

        Assert.Equal(tried, string.Join(",", sent.Select(s => s.Place)));
    }

    [Fact]
    public async Task Deliver_PutsTheTextInADm_ButNeverInBotCommands()
    {
        var sent = await DeliverAsync(channel: null, dmFails: true);

        Assert.Equal("<@1> reminder: \"secret\"", sent.Single(s => s.Place == "dm").Text);
        var ping = sent.Single(s => s.Place == "bot commands").Text;
        Assert.StartsWith("<@1>", ping);
        Assert.DoesNotContain("secret", ping);
    }

    /// <summary>What was tried, in order. <paramref name="channel"/>: true sends, false has no channel, null throws.</summary>
    private static async Task<List<(string Place, string Text)>> DeliverAsync(bool? channel, bool dmFails)
    {
        var sent = new List<(string Place, string Text)>();
        await ReminderService.Deliver(new ReminderItem { UserId = 1, ChannelId = 2, Message = "secret" },
            () =>
            {
                sent.Add(("channel", ""));
                return channel is { } found ? Task.FromResult(found) : throw new InvalidOperationException("No access");
            },
            text =>
            {
                sent.Add(("dm", text));
                return dmFails ? throw new InvalidOperationException("DMs are closed") : Task.CompletedTask;
            },
            text =>
            {
                sent.Add(("bot commands", text));
                return Task.CompletedTask;
            },
            _ => Task.CompletedTask);
        return sent;
    }

    [Fact]
    public async Task SendEach_SendsTheNextOne_AfterOneFails()
    {
        var sent = new List<string>();
        var failures = new List<string>();

        await ReminderService.SendEach(
            [new ReminderItem { Message = "first" }, new ReminderItem { Message = "second" }],
            r =>
            {
                if (r.Message == "first") throw new InvalidOperationException("boom");
                sent.Add(r.Message);
                return Task.CompletedTask;
            },
            (r, e) =>
            {
                failures.Add($"{r.Message}: {e.Message}");
                return Task.CompletedTask;
            });

        Assert.Equal(["second"], sent);
        Assert.Equal(["first: boom"], failures);
    }

    #region Due reminders

    // What Deliver does when Discord is down: the channel, the DM and the bot commands channel all fail.
    private static Task AllPlacesFail(ReminderItem reminder) => ReminderService.Deliver(reminder,
        () => throw new InvalidOperationException("down"),
        _ => throw new InvalidOperationException("down"),
        _ => throw new InvalidOperationException("down"),
        _ => Task.CompletedTask);

    [Fact]
    public async Task SendDue_KeepsAReminderNoPlaceTook_AndSendsItFiveMinutesLater()
    {
        using var reminders = new Reminders();
        reminders.Add(user: 1, "tea", Now);

        await reminders.Service.SendDue(() => Now, AllPlacesFail);
        Assert.Single(reminders.Service.GetUserReminders(1));

        var sent = new List<string>();
        Task Send(ReminderItem r)
        {
            sent.Add(r.Message);
            return Task.CompletedTask;
        }
        await reminders.Service.SendDue(() => Now.AddMinutes(5).AddSeconds(-1), Send);
        Assert.Empty(sent);

        await reminders.Service.SendDue(() => Now.AddMinutes(5), Send);
        await reminders.Service.SendDue(() => Now.AddHours(1), Send);

        Assert.Equal(["tea"], sent);
        Assert.Empty(reminders.Service.GetUserReminders(1));
    }

    [Fact]
    public async Task SendDue_GivesUp_WhenOverADayLate()
    {
        using var reminders = new Reminders();
        reminders.Add(user: 1, "tea", Now);

        await reminders.Service.SendDue(() => Now.AddHours(24), AllPlacesFail);
        Assert.Single(reminders.Service.GetUserReminders(1));
        reminders.Log.Lines.Clear();

        await reminders.Service.SendDue(() => Now.AddHours(24).AddMinutes(5), AllPlacesFail);

        Assert.Empty(reminders.Service.GetUserReminders(1));
        Assert.Contains("Gave up", Assert.Single(reminders.Log.Lines));
    }

    [Fact]
    public async Task SendDue_SkipsAReminderDeletedWhileAnEarlierOneIsSent()
    {
        using var reminders = new Reminders();
        reminders.Add(user: 1, "first", Now);
        reminders.Add(user: 2, "second", Now);
        var sent = new List<string>();

        await reminders.Service.SendDue(() => Now, r =>
        {
            sent.Add(r.Message);
            reminders.Service.RemoveReminders(User(2));
            return Task.CompletedTask;
        });

        Assert.Equal(["first"], sent);
    }

    [Fact]
    public async Task SendDue_DoesNotBringBackAReminderDeletedWhileItFailed()
    {
        using var reminders = new Reminders();
        reminders.Add(user: 1, "tea", Now);

        await reminders.Service.SendDue(() => Now, r =>
        {
            reminders.Service.RemoveReminders(User(1));
            return AllPlacesFail(r);
        });

        Assert.Empty(reminders.Service.GetUserReminders(1));
    }

    [Fact]
    public async Task SendDue_SendsTheSecond_WhenTheFirstFails()
    {
        using var reminders = new Reminders();
        reminders.Add(user: 1, "first", Now);
        reminders.Add(user: 2, "second", Now);
        var sent = new List<string>();

        await reminders.Service.SendDue(() => Now, r =>
        {
            if (r.UserId == 1) return AllPlacesFail(r);
            sent.Add(r.Message);
            return Task.CompletedTask;
        });

        Assert.Equal(["second"], sent);
        Assert.Single(reminders.Service.GetUserReminders(1));
        Assert.Empty(reminders.Service.GetUserReminders(2));
    }

    [Fact]
    public async Task IsRunning_IsFalseAfterACrash_EvenWhenLoggingItFails()
    {
        using var reminders = new Reminders(loop: true);
        reminders.Log.Fails = true;
        // Saving fails on a folder in the file's place, which ends the loop.
        File.Delete(reminders.SavedFile);
        Directory.CreateDirectory(reminders.SavedFile);
        reminders.Add(user: 1, "tea", DateTime.Now.AddDays(1));

        for (var i = 0; i < 100 && reminders.Service.IsRunning; i++)
            await Task.Delay(100);
        Assert.False(reminders.Service.IsRunning);

        Directory.Delete(reminders.SavedFile);
        reminders.Log.Fails = false;
        Assert.True(reminders.Service.RestartService());
        // The restarted loop saves at once: wait for it, so that the folder isn't deleted meanwhile.
        for (var i = 0; i < 100 && !File.Exists(reminders.SavedFile); i++)
            await Task.Delay(100);
        Assert.True(File.Exists(reminders.SavedFile));
    }

    [Fact]
    public async Task RestartService_AfterAFailedSave_KeepsTheRemindersInMemory_AndSavesThem()
    {
        using var reminders = new Reminders(loop: true);
        File.Delete(reminders.SavedFile);
        Directory.CreateDirectory(reminders.SavedFile);
        reminders.Add(user: 1, "tea", DateTime.Now.AddDays(1));
        for (var i = 0; i < 100 && reminders.Service.IsRunning; i++)
            await Task.Delay(100);
        Assert.False(reminders.Service.IsRunning);

        // The file is an old copy, with a reminder that was sent since.
        Directory.Delete(reminders.SavedFile);
        File.WriteAllText(reminders.SavedFile, """[{"UserId":2,"Message":"sent"}]""");
        Assert.True(reminders.Service.RestartService());

        Assert.Equal("tea", Assert.Single(reminders.Service.GetUserReminders(1)).Message);
        Assert.Empty(reminders.Service.GetUserReminders(2));
        for (var i = 0; i < 100 && !File.ReadAllText(reminders.SavedFile).Contains("tea"); i++)
            await Task.Delay(100);
        var saved = File.ReadAllText(reminders.SavedFile);
        Assert.Contains("tea", saved);
        Assert.DoesNotContain("sent", saved);
    }

    [Theory]
    [InlineData(-1, -1, 2)]
    [InlineData(0, 2, 0)]
    [InlineData(1, 1, 1)]
    [InlineData(3, -1, 2)]
    public void RemoveReminders_ByNumber(int number, int removed, int left)
    {
        using var reminders = new Reminders();
        reminders.Add(user: 1, "first", Now);
        reminders.Add(user: 1, "second", Now);

        Assert.Equal(removed, reminders.Service.RemoveReminders(User(1), number));
        Assert.Equal(left, reminders.Service.GetUserReminders(1).Count);
    }

    /// <summary>A service with its own folder. Without <c>loop</c> it starts as if shutting down, so only the test sends.</summary>
    private sealed class Reminders : IDisposable
    {
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("udc-reminders-");
        private readonly CancellationTokenSource _shutdown = new();

        public Reminders(bool loop = false)
        {
            if (!loop) _shutdown.Cancel();
            Service = new ReminderService(new DiscordSocketClient(), Log, new BotSettings { ServerRootPath = _folder.FullName }, _shutdown);
        }

        public ReminderService Service { get; }
        public RecordingLog Log { get; } = new();
        public string SavedFile => Path.Combine(_folder.FullName, "reminders.json");

        public void Add(ulong user, string message, DateTime when) =>
            Service.AddReminder(new ReminderItem { UserId = user, Message = message, When = when });

        public void Dispose()
        {
            _shutdown.Cancel();
            _folder.Delete(recursive: true);
        }
    }

    private sealed class RecordingLog : ILoggingService
    {
        public List<string> Lines { get; } = [];
        public bool Fails { get; set; }

        public Task Log(LogBehaviour behaviour, string message, ExtendedLogSeverity severity = ExtendedLogSeverity.Info, Embed? embed = null)
        {
            Lines.Add(message);
            return Fails ? Task.FromException(new InvalidOperationException("No log")) : Task.CompletedTask;
        }

        public Task<IUserMessage?> LogComponentsToChannel(MessageComponent components, IReadOnlyCollection<FileAttachment>? files = null,
            LogTopic topic = LogTopic.General) => Task.FromResult<IUserMessage?>(null);
    }

    #endregion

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
