using Discord;
using DiscordBot.Services.Logging;
using DiscordBot.Services.Moderation;
using DiscordBot.Services.Server;

namespace DiscordBot.Tests.Services;

public class TemporaryChannelSweeperTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Retention = TimeSpan.FromHours(24);

    private readonly FixedTime _time = new();
    private readonly BotDeletionRegistry _registry = new();
    private readonly FakeChannel _channel;
    private readonly ulong _notice = IdAt(500);

    public TemporaryChannelSweeperTests()
    {
        _channel = new FakeChannel(id => _registry.Contains(id, Now));
        _channel.Add(_notice);
    }

    private static ulong IdAt(double hoursAgo, uint sequence = 0) => SnowflakeUtils.ToSnowflake(Now - TimeSpan.FromHours(hoursAgo)) + sequence;

    private Task<TemporarySweepResult> Run(int maxSlow = 500) =>
        new TemporaryChannelSweeper(_registry, TimeSpan.Zero, _time).RunAsync(_channel, Retention, _notice, maxSlow, default);

    [Fact]
    public async Task DeletesOldMessages_KeepsRecentPinnedAndTheNotice()
    {
        _channel.Add(IdAt(23));
        _channel.Add(IdAt(24));
        _channel.Add(IdAt(30), pinned: true);
        for (uint i = 0; i < 3; i++)
            _channel.Add(IdAt(40, i));

        var result = await Run();

        Assert.Equal(new[] { _notice, IdAt(30), IdAt(24), IdAt(23) }, _channel.Ids);
        Assert.Equal(3, result.Deleted);
        Assert.False(result.MoreWaiting);
        Assert.False(result.NoticeMissing);
        Assert.Equal(3, Assert.Single(_channel.Bulks).Count);
        Assert.Empty(_channel.Singles);
    }

    [Fact]
    public async Task AQuietChannel_TakesOneRequest()
    {
        await Run();
        Assert.Equal(1, _channel.Requests);
    }

    [Fact]
    public async Task ALongHistory_IsDeletedInBulksOfAtMost100()
    {
        for (uint i = 0; i < 250; i++)
            _channel.Add(IdAt(48, i));

        var result = await Run();

        Assert.Equal(250, result.Deleted);
        Assert.Equal([_notice], _channel.Ids);
        Assert.All(_channel.Bulks, b => Assert.InRange(b.Count, 2, 100));
    }

    [Fact]
    public async Task OneMessage_IsNotABulkDelete()
    {
        _channel.Add(IdAt(25));
        Assert.Equal(1, (await Run()).Deleted);
        Assert.Empty(_channel.Bulks);
    }

    [Fact]
    public async Task MessagesNearTwoWeeksOld_GoOneAtATime_UpToTheLimit()
    {
        _channel.Add(IdAt(26, 0));
        _channel.Add(IdAt(26, 1));
        for (uint i = 0; i < 5; i++)
            _channel.Add(IdAt(13.8 * 24, i));

        var first = await Run(maxSlow: 3);
        Assert.Equal((5, 3, true), (first.Deleted, first.SlowDeletes, first.MoreWaiting));
        Assert.Equal(2, Assert.Single(_channel.Bulks).Count);
        Assert.False(first.NoticeMissing); // It wasn't reached, which isn't the same as gone.

        var second = await Run(maxSlow: 3);
        Assert.Equal((2, false), (second.Deleted, second.MoreWaiting));
    }

    [Fact]
    public async Task EveryDelete_IsRegisteredFirst_AndAFailedOneIsNot()
    {
        _channel.Add(IdAt(30, 0));
        _channel.Add(IdAt(30, 1));
        _channel.Add(IdAt(400));
        await Run();
        Assert.Equal(3, _channel.RegisteredAtDelete.Count);
        Assert.DoesNotContain(false, _channel.RegisteredAtDelete);

        _channel.Fail = true;
        _channel.Add(IdAt(31, 0));
        _channel.Add(IdAt(31, 1));
        var result = await Run();
        Assert.Equal(2, result.Failed);
        Assert.NotNull(result.Error);
        Assert.False(_registry.Contains(IdAt(31, 0), Now));
    }

    [Fact]
    public async Task RepeatedFailures_StopTheRun()
    {
        for (uint i = 0; i < 10; i++)
            _channel.Add(IdAt(400, i));
        _channel.Fail = true;

        var result = await Run();

        Assert.Equal(LogSweeper.MaxFailuresInARow, result.Failed);
        Assert.NotNull(result.Error);
        Assert.False(result.NoticeMissing);
    }

    [Fact]
    public async Task ADeletedNotice_IsReported()
    {
        _channel.Remove(_notice);
        Assert.True((await Run()).NoticeMissing);
    }

    [Fact]
    public async Task ARecentNotice_IsNotReported()
    {
        var result = await new TemporaryChannelSweeper(_registry, TimeSpan.Zero, _time).RunAsync(_channel, Retention, IdAt(1), 500, default);
        Assert.False(result.NoticeMissing);
    }

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeChannel(Func<ulong, bool> isRegistered) : ITemporaryChannel
    {
        private readonly SortedDictionary<ulong, bool> _messages = [];

        public string Name => "voice";
        public IEnumerable<ulong> Ids => _messages.Keys;
        public List<IReadOnlyCollection<ulong>> Bulks { get; } = [];
        public List<ulong> Singles { get; } = [];
        public List<bool> RegisteredAtDelete { get; } = [];
        public int Requests { get; private set; }
        public bool Fail { get; set; }

        public void Add(ulong id, bool pinned = false) => _messages.Add(id, pinned);
        public void Remove(ulong id) => _messages.Remove(id);

        public Task<IReadOnlyCollection<SweepMessage>> ReadBeforeAsync(ulong beforeId, CancellationToken cancel)
        {
            Requests++;
            return Task.FromResult<IReadOnlyCollection<SweepMessage>>(
                _messages.Where(m => m.Key < beforeId).Reverse().Take(100).Select(m => new SweepMessage(m.Key, 7, m.Value)).ToList());
        }

        public Task DeleteAsync(ulong messageId, CancellationToken cancel)
        {
            Singles.Add(messageId);
            Delete([messageId]);
            return Task.CompletedTask;
        }

        public Task BulkDeleteAsync(IReadOnlyCollection<ulong> messageIds, CancellationToken cancel)
        {
            Assert.InRange(messageIds.Count, 2, 100);
            Assert.All(messageIds, id => Assert.True(Now - SnowflakeUtils.FromSnowflake(id) < TimeSpan.FromDays(14)));
            Bulks.Add(messageIds);
            Delete(messageIds);
            return Task.CompletedTask;
        }

        private void Delete(IReadOnlyCollection<ulong> ids)
        {
            Requests++;
            RegisteredAtDelete.AddRange(ids.Select(isRegistered));
            if (Fail)
                throw new InvalidOperationException("Discord said no");
            foreach (var id in ids)
                Assert.True(_messages.Remove(id));
        }
    }
}
