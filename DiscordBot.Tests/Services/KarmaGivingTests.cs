using System.Reflection;
using Discord;
using DiscordBot.Extensions;
using DiscordBot.Services;
using DiscordBot.Services.Logging;
using DiscordBot.Services.Profiles;
using DiscordBot.Settings;

namespace DiscordBot.Tests.Services;

/// <summary>A "thanks" message starts with <c>TryStart</c>, the Thank menu with <c>Refusal</c>; the rest is the same for both.</summary>
public class KarmaGivingTests
{
    private const int CooldownSeconds = 60;
    private const int MinJoinSeconds = 600;

    private readonly Repo _repo = Repo.Create();
    private readonly RecordingLog _log = new();

    private KarmaGiving Giving(IServerUserRepo? repo = null) => new(CooldownSeconds, MinJoinSeconds,
        () => repo ?? (IServerUserRepo)(object)_repo,
        channel => LogChannels.IsComplaintChannel(new ChannelSettings { ComplaintPrefix = "Complaint" }, channel, _ => null),
        _log);

    [Fact]
    public void AThanksMessage_AndTheMenu_ShareOneCooldown()
    {
        var giving = Giving();

        Assert.Equal(ThankCheck.Allowed, giving.TryStart(Member(1), out _));
        Assert.Matches("^You must wait (59|60) seconds", giving.Refusal(Member(1), User(2)));

        Assert.Null(giving.Refusal(Member(3), User(2)));
        Assert.Equal(ThankCheck.Cooldown, giving.TryStart(Member(3), out var wait));
        Assert.InRange(wait.TotalSeconds, 1, CooldownSeconds);
    }

    [Fact]
    public void SomeoneWhoJustJoined_CantGiveKarmaEitherWay()
    {
        var giving = Giving();
        var newcomer = Member(1, joinedSecondsAgo: MinJoinSeconds - 60);

        Assert.Equal(ThankCheck.TooNew, giving.TryStart(newcomer, out _));
        Assert.Equal("You joined the server too recently to give karma.", giving.Refusal(newcomer, User(2)));
        // Neither attempt started a cooldown.
        Assert.Equal(ThankCheck.Allowed, giving.TryStart(Member(1), out _));
    }

    [Fact]
    public void TheMenu_RefusesYourselfAndBots_WithoutStartingACooldown()
    {
        var giving = Giving();

        Assert.Equal("You can't give karma to yourself.", giving.Refusal(Member(1), User(1)));
        Assert.Equal("Bots can't receive karma.", giving.Refusal(Member(1), User(2, bot: true)));
        Assert.Equal("Bots can't receive karma.", giving.Refusal(Member(1), User(2, webhook: true)));

        Assert.Equal(ThankCheck.Allowed, giving.TryStart(Member(1), out _));
    }

    [Fact]
    public async Task Karma_IsCounted_ForUsersThatAreNotCachedMembers()
    {
        var giving = Giving();

        var announcement = await giving.GiveAsync(Member(1), [User(2), User(3)]);

        Assert.Equal("**user1** gave karma to **user2** and **user3**.", announcement);
        Assert.Equal(["IncrementKarma 2", "IncrementKarma 3", "IncrementKarmaGiven 1"], _repo.Calls);
        Assert.Empty(_log.Lines);
    }

    [Fact]
    public async Task AFailedWrite_LeavesNoCooldown()
    {
        _repo.Fails = true;
        var giving = Giving();
        giving.TryStart(Member(1), out _);

        await Assert.ThrowsAsync<InvalidOperationException>(() => giving.GiveAsync(Member(1), [User(2)]));

        Assert.Equal(ThankCheck.Allowed, giving.TryStart(Member(1), out _));
    }

    [Theory]
    [InlineData("complaint-1a2b", true)]
    [InlineData("general", false)]
    public async Task OnlyKarmaOutsideComplaintTickets_IsLogged(string name, bool isPrivate)
    {
        var giving = Giving();
        var channel = LogChannelsTests.FakeChannel.Create<ITextChannel>(name, null);

        await giving.LogAsync("**a** gave karma to **b**.", channel);

        Assert.Equal(isPrivate, giving.IsPrivate(channel));
        Assert.Equal(isPrivate ? [] : [$"**a** gave karma to **b**. in channel {name}"], _log.Lines);
    }

    [Fact]
    public async Task AnUnknownChannel_IsTreatedAsPrivate()
    {
        var giving = Giving();

        await giving.LogAsync("**a** gave karma to **b**.", null);

        Assert.True(giving.IsPrivate(null));
        Assert.Empty(_log.Lines);
    }

    private static IUser User(ulong id, bool bot = false, bool webhook = false) =>
        Fake.Create<IUser>(new() { ["get_Id"] = id, ["get_IsBot"] = bot, ["get_IsWebhook"] = webhook, ["get_Username"] = $"user{id}" });

    private static IGuildUser Member(ulong id, int joinedSecondsAgo = 24 * 60 * 60) =>
        Fake.Create<IGuildUser>(new()
        {
            ["get_Id"] = id,
            ["get_Username"] = $"user{id}",
            ["get_JoinedAt"] = (DateTimeOffset?)DateTimeOffset.Now.AddSeconds(-joinedSecondsAgo),
        });

    /// <summary>Records the karma writes; anything else the repository offers isn't expected.</summary>
    public class Repo : DispatchProxy
    {
        public List<string> Calls { get; } = [];
        public bool Fails { get; set; }

        public static Repo Create() => (Repo)(object)Create<IServerUserRepo, Repo>();

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            if (method!.Name is not ("IncrementKarma" or "IncrementKarmaGiven"))
                throw new NotSupportedException(method.Name);
            if (Fails)
                return Task.FromException(new InvalidOperationException("no database"));

            Calls.Add($"{method.Name} {args![0]}");
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingLog : ILoggingService
    {
        public List<string> Lines { get; } = [];
        public Task Log(LogBehaviour behaviour, string message, ExtendedLogSeverity severity = ExtendedLogSeverity.Info, Embed? embed = null)
        {
            Lines.Add(message);
            return Task.CompletedTask;
        }
        public Task<IUserMessage?> LogComponentsToChannel(MessageComponent components, IReadOnlyCollection<FileAttachment>? files = null, LogTopic topic = LogTopic.General) => Task.FromResult<IUserMessage?>(null);
    }

    /// <summary>A Discord object that only answers the members it is given.</summary>
    public class Fake : DispatchProxy
    {
        private Dictionary<string, object?> _values = [];

        public static T Create<T>(Dictionary<string, object?> values) where T : class
        {
            var fake = Create<T, Fake>();
            ((Fake)(object)fake)._values = values;
            return fake;
        }

        protected override object? Invoke(MethodInfo? method, object?[]? args) =>
            _values.TryGetValue(method!.Name, out var value) ? value : throw new NotSupportedException(method.Name);
    }
}
