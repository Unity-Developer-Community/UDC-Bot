using Discord;
using DiscordBot.Services.Logging;
using DiscordBot.Services.Moderation;
using DiscordBot.Settings;

namespace DiscordBot.Tests.Services;

public class LogSweeperTests
{
    private const ulong Bot = 42, Other = 7;
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    private readonly FixedTime _time = new() { Now = Now };
    private readonly BotDeletionRegistry _registry = new();

    private static ulong IdAt(double daysAgo, uint sequence = 0) => SnowflakeUtils.ToSnowflake(Now - TimeSpan.FromDays(daysAgo)) + sequence;

    private LogSweeper Sweeper(int max = 1000, bool dryRun = false, params FakeChannel[] channels) =>
        new(channels, Bot, _registry, Retention, max, dryRun, TimeSpan.Zero, _time);

    private FakeChannel Channel(string name = "logs") => new(name, id => _registry.Contains(id, _time.Now));

    #region Selection

    [Fact]
    public void ShouldDelete_OnlyOwnUnpinnedMessagesBeforeTheCutoff()
    {
        var cutoff = Now - Retention;

        Assert.True(LogSweeper.ShouldDelete(new(IdAt(31), Bot, false), Bot, cutoff));
        Assert.False(LogSweeper.ShouldDelete(new(IdAt(31), Bot, true), Bot, cutoff));
        Assert.False(LogSweeper.ShouldDelete(new(IdAt(29), Bot, false), Bot, cutoff));
        Assert.False(LogSweeper.ShouldDelete(new(IdAt(30), Bot, false), Bot, cutoff));
    }

    [Theory]
    [InlineData(Other, Bot)]
    [InlineData(0ul, Bot)]
    [InlineData(0ul, 0ul)] // The bot's own ID isn't known.
    public void ShouldDelete_NeverAnotherAuthor(ulong author, ulong bot) =>
        Assert.False(LogSweeper.ShouldDelete(new(IdAt(400), author, false), bot, Now - Retention));

    #endregion

    #region Sweep

    [Fact]
    public async Task FirstRun_WalksWholeHistory_LeavesOthersPinnedAndRecent()
    {
        var channel = Channel();
        for (uint i = 0; i < 250; i++)
            channel.Add(IdAt(100, i), i % 2 == 0 ? Bot : Other);
        channel.Add(IdAt(50), Bot, pinned: true);
        channel.Add(IdAt(5), Bot);

        var result = Assert.Single(await Sweeper(channels: channel).RunAsync(default));

        Assert.Equal(125, result.Count);
        Assert.False(result.MoreWaiting);
        Assert.Equal(127, channel.Messages.Count);
        Assert.DoesNotContain(channel.Messages, m => m.AuthorId == Bot && !m.IsPinned && m.Id < IdAt(30));
        Assert.All(channel.Deleted, m => Assert.Equal(Bot, m.AuthorId));
    }

    [Fact]
    public async Task Deletes_AreRegisteredFirst()
    {
        var channel = Channel();
        channel.Add(IdAt(31), Bot);

        await Sweeper(channels: channel).RunAsync(default);

        Assert.True(Assert.Single(channel.RegisteredAtDelete));
    }

    [Fact]
    public async Task LaterRuns_OnlyReadWhatExpiredSince()
    {
        var channel = Channel();
        for (uint i = 0; i < 300; i++)
            channel.Add(IdAt(100, i), Other);
        channel.Add(IdAt(29.5), Bot);
        var sweeper = Sweeper(channels: channel);
        await sweeper.RunAsync(default);
        channel.Reads = 0;

        _time.Now += TimeSpan.FromHours(1);
        Assert.Equal(0, Assert.Single(await sweeper.RunAsync(default)).Count);
        Assert.Equal(1, channel.Reads);

        _time.Now += TimeSpan.FromHours(12);
        Assert.Equal(1, Assert.Single(await sweeper.RunAsync(default)).Count);
        Assert.Equal(2, channel.Reads);
    }

    [Fact]
    public async Task Cap_StopsTheRun_AndTheNextOneContinues()
    {
        var channel = Channel();
        for (uint i = 0; i < 250; i++)
            channel.Add(IdAt(100, i), Bot);
        var sweeper = Sweeper(max: 110, channels: channel);

        var counts = new List<(int, bool)>();
        for (var run = 0; run < 4; run++)
        {
            var result = Assert.Single(await sweeper.RunAsync(default));
            counts.Add((result.Count, result.MoreWaiting));
            _time.Now += TimeSpan.FromHours(1);
        }

        Assert.Equal([(110, true), (110, true), (30, false), (0, false)], counts);
        Assert.Empty(channel.Messages);
    }

    [Fact]
    public async Task Cap_IsForAllChannels_AndOneWithALongHistoryDoesNotTakeItAll()
    {
        FakeChannel big = Channel("big"), small = Channel("small");
        for (uint i = 0; i < 300; i++)
            big.Add(IdAt(100, i), Bot);
        for (uint i = 0; i < 5; i++)
            small.Add(IdAt(100, i), Bot);

        foreach (var order in new[] { new[] { big, small }, [small, big] })
        {
            var results = await Sweeper(max: 100, channels: order).RunAsync(default);
            Assert.Equal(100, results.Sum(r => r.Count));
            Assert.Empty(small.Messages);
            for (uint i = 0; i < 5; i++)
                small.Add(IdAt(100, i), Bot);
        }
    }

    [Fact]
    public async Task NewlyExpired_GoesBeforeTheRestOfTheHistory()
    {
        var channel = Channel();
        for (uint i = 0; i < 50; i++)
            channel.Add(IdAt(100, i), Bot);
        channel.Add(IdAt(29.99), Bot);
        var sweeper = Sweeper(max: 10, channels: channel);
        await sweeper.RunAsync(default);

        _time.Now += TimeSpan.FromHours(1);
        await sweeper.RunAsync(default);

        Assert.DoesNotContain(channel.Messages, m => m.Id == IdAt(29.99));
        Assert.Equal(31, channel.Messages.Count);
    }

    [Fact]
    public async Task FailedChannel_DoesNotStopTheOthers_AndIsReadAgain()
    {
        FakeChannel broken = Channel("broken"), working = Channel("working");
        broken.Add(IdAt(31), Bot);
        working.Add(IdAt(31), Bot);
        broken.ReadError = new InvalidOperationException("no access");

        foreach (var order in new[] { new[] { broken, working }, [working, broken] })
        {
            broken.ReadError = new InvalidOperationException("no access");
            var sweeper = Sweeper(channels: order);
            var results = await sweeper.RunAsync(default);
            Assert.Empty(working.Messages);
            var failed = results.Single(r => r.Name == "broken");
            Assert.Equal("no access", failed.Error);
            Assert.True(failed.MoreWaiting);

            broken.ReadError = null;
            await sweeper.RunAsync(default);
            Assert.Empty(broken.Messages);
            broken.Add(IdAt(31), Bot);
            working.Add(IdAt(31), Bot);
        }
    }

    [Fact]
    public async Task FailedDelete_IsUnregistered_AndTriedAgainNextRun()
    {
        var channel = Channel();
        for (uint i = 0; i < 3; i++)
            channel.Add(IdAt(31, i), Bot);
        channel.FailDeletes.Add(IdAt(31, 1));
        var sweeper = Sweeper(channels: channel);

        var first = Assert.Single(await sweeper.RunAsync(default));
        Assert.Equal((2, 1, true), (first.Count, first.Failed, first.MoreWaiting));
        Assert.False(_registry.Contains(IdAt(31, 1), _time.Now));

        channel.FailDeletes.Clear();
        var second = Assert.Single(await sweeper.RunAsync(default));
        Assert.Equal((1, 0, false), (second.Count, second.Failed, second.MoreWaiting));
        Assert.Empty(channel.Messages);
    }

    [Fact]
    public async Task FailedDelete_PinnedSince_IsLeftAlone()
    {
        var channel = Channel();
        channel.Add(IdAt(31), Bot);
        channel.FailDeletes.Add(IdAt(31));
        var sweeper = Sweeper(channels: channel);
        await sweeper.RunAsync(default);

        channel.FailDeletes.Clear();
        channel.Messages.Clear();
        channel.Add(IdAt(31), Bot, pinned: true);
        await sweeper.RunAsync(default);

        Assert.Single(channel.Messages);
    }

    [Fact]
    public async Task FailuresInARow_StopTheChannel()
    {
        var channel = Channel();
        for (uint i = 0; i < 20; i++)
        {
            channel.Add(IdAt(31, i), Bot);
            channel.FailDeletes.Add(IdAt(31, i));
        }

        var result = Assert.Single(await Sweeper(channels: channel).RunAsync(default));

        Assert.Equal(LogSweeper.MaxFailuresInARow, result.Failed);
        Assert.NotNull(result.Error);
        Assert.True(result.MoreWaiting);
    }

    [Fact]
    public async Task DryRun_CountsEverything_DeletesNothing()
    {
        var channel = Channel();
        for (uint i = 0; i < 250; i++)
            channel.Add(IdAt(100, i), Bot);
        channel.Add(IdAt(29.99), Bot);
        var sweeper = Sweeper(max: 10, dryRun: true, channels: channel);

        Assert.Equal(250, Assert.Single(await sweeper.RunAsync(default)).Count);
        _time.Now += TimeSpan.FromHours(1);
        Assert.Equal(251, Assert.Single(await sweeper.RunAsync(default)).Count);

        Assert.Equal(251, channel.Messages.Count);
        Assert.Empty(channel.Deleted);
    }

    [Fact]
    public async Task Cancelled_Throws()
    {
        var channel = Channel();
        channel.Add(IdAt(31), Bot);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Sweeper(channels: channel).RunAsync(cts.Token));
        Assert.Single(channel.Messages);
    }

    #endregion

    #region Log line

    [Fact]
    public void Line_Deleted_ListsChannelsAndProblems()
    {
        var line = LogRetentionService.Line(
            [new("BotAnnouncement", 10, 0, true, null), new("MessageAudit", 0, 0, true, "no access"), new("AutoMod", 2, 1, true, null)],
            new LogRetentionSettings { DryRun = false });

        Assert.Equal("Deleted 12 log messages older than 30 days (BotAnnouncement 10, AutoMod 2). More are waiting for the next run. " +
                     "MessageAudit stopped early: no access. AutoMod: 1 could not be deleted.", line);
    }

    [Fact]
    public void Line_DryRun_SaysNothingWasDeleted() =>
        Assert.Equal("Dry run, nothing deleted: found 1200 log messages older than 30 days (BotAnnouncement 1200). At most 500 would go per run.",
            LogRetentionService.Line([new("BotAnnouncement", 1200, 0, false, null)], new LogRetentionSettings()));

    #endregion

    private sealed class FixedTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Pages like Discord: up to 100 messages before an ID, newest first, whoever wrote them.</summary>
    private sealed class FakeChannel(string name, Func<ulong, bool> isRegistered) : ISweepChannel
    {
        public string Name => name;
        public List<SweepMessage> Messages { get; } = [];
        public List<SweepMessage> Deleted { get; } = [];
        public List<bool> RegisteredAtDelete { get; } = [];
        public HashSet<ulong> FailDeletes { get; } = [];
        public Exception? ReadError { get; set; }
        public int Reads { get; set; }

        public void Add(ulong id, ulong author, bool pinned = false) => Messages.Add(new SweepMessage(id, author, pinned));

        public Task<IReadOnlyCollection<SweepMessage>> ReadBeforeAsync(ulong beforeId, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            Reads++;
            if (ReadError != null)
                throw ReadError;
            return Task.FromResult<IReadOnlyCollection<SweepMessage>>(
                Messages.Where(m => m.Id < beforeId).OrderByDescending(m => m.Id).Take(100).ToList());
        }

        public Task DeleteAsync(ulong messageId, CancellationToken cancel)
        {
            RegisteredAtDelete.Add(isRegistered(messageId));
            if (FailDeletes.Contains(messageId))
                throw new InvalidOperationException("Discord said no");
            var message = Messages.Single(m => m.Id == messageId);
            Messages.Remove(message);
            Deleted.Add(message);
            return Task.CompletedTask;
        }
    }
}
