using Discord;
using DiscordBot.Services.Logging;
using DiscordBot.Services.Moderation;
using DiscordBot.Services.Server;

namespace DiscordBot.Tests.Services;

public class ForumExpiryTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Retention = TimeSpan.FromDays(28);

    private readonly FixedTime _time = new() { Now = Start };
    private readonly BotDeletionRegistry _registry = new();
    private readonly FakeForum _forum;
    private readonly ForumExpiry _expiry;

    public ForumExpiryTests()
    {
        _forum = new FakeForum(id => _registry.Contains(id, _time.Now));
        _expiry = new ForumExpiry(_registry, TimeSpan.Zero, _time);
    }

    private static DateTimeOffset Ago(double days) => Start - TimeSpan.FromDays(days);
    private static ulong IdAt(double daysAgo) => SnowflakeUtils.ToSnowflake(Ago(daysAgo));

    private Task<ForumExpiryResult> Run(int maxChecks = 200) => _expiry.RunAsync(_forum, Retention, maxChecks, default);

    [Fact]
    public async Task DeletesQuietPosts_ActiveOrArchived()
    {
        _forum.Add(IdAt(40), lastMessage: 29);                 // still active for Discord
        _forum.Add(IdAt(60), lastMessage: 29, archived: 26);   // archived after the cutoff, last written in before it
        _forum.Add(IdAt(90), lastMessage: 80, archived: 73);

        var result = await Run();

        Assert.Empty(_forum.Posts);
        Assert.Equal((3, false), (result.Deleted, result.MoreWaiting));
        Assert.DoesNotContain(false, _forum.RegisteredAtDelete);
    }

    [Fact]
    public async Task KeepsPinnedYoungAndActivePosts()
    {
        _forum.Add(IdAt(400), lastMessage: 400, pinned: true);
        _forum.Add(IdAt(401), lastMessage: 401, archived: 390, pinned: true);
        _forum.Add(IdAt(27), lastMessage: 27);
        _forum.Add(IdAt(100), lastMessage: 1);
        _forum.Add(IdAt(101), lastMessage: 27, archived: 24);

        Assert.Equal(0, (await Run()).Deleted);
        Assert.Equal(5, _forum.Posts.Count);
    }

    [Fact]
    public async Task ANewMessage_KeepsAPostThatDiscordArchivedLongAgo()
    {
        // The list and the message can disagree when someone writes while a run is going on.
        _forum.Add(IdAt(90), lastMessage: 0, archived: 60);
        Assert.Equal(0, (await Run()).Deleted);
    }

    [Fact]
    public async Task APostWithoutMessages_CountsFromItsArchiveDateOrCreation()
    {
        _forum.Add(IdAt(30), lastMessage: null);
        _forum.Add(IdAt(50), lastMessage: null, archived: 25);
        Assert.Equal(1, (await Run()).Deleted);
        Assert.Equal(IdAt(50), Assert.Single(_forum.Posts).Key);
    }

    [Fact]
    public async Task AnActivePost_IsReadAgainOnlyWhenItCouldHaveExpired()
    {
        _forum.Add(IdAt(100), lastMessage: 10);
        await Run();
        _time.Now = Start.AddDays(17);
        await Run();
        Assert.Equal(1, _forum.MessageReads);

        _time.Now = Start.AddDays(19);
        Assert.Equal(1, (await Run()).Deleted);
        Assert.Equal(2, _forum.MessageReads);
    }

    [Fact]
    public async Task ManyArchivedPosts_ArePaged_UpToTheLimit()
    {
        for (var i = 0; i < 250; i++)
            _forum.Add(IdAt(100 + i), lastMessage: 99 + i, archived: 92 + i);

        var first = await Run();
        Assert.Equal((200, 200, true), (first.Deleted, first.Checked, first.MoreWaiting));
        var second = await Run();
        Assert.Equal((50, false), (second.Deleted, second.MoreWaiting));
    }

    [Fact]
    public async Task RepeatedFailures_StopTheRun_AndAreNotRegistered()
    {
        for (var i = 0; i < 10; i++)
            _forum.Add(IdAt(40 + i), lastMessage: 40 + i);
        _forum.FailDeletes = true;

        var result = await Run();

        Assert.Equal(LogSweeper.MaxFailuresInARow, result.Failed);
        Assert.NotNull(result.Error);
        Assert.All(_forum.Posts.Keys, id => Assert.False(_registry.Contains(id, Start)));
    }

    private sealed class FixedTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeForum(Func<ulong, bool> isRegistered) : IExpiringForum
    {
        public Dictionary<ulong, (ForumPost Post, ulong? Newest)> Posts { get; } = [];
        public List<bool> RegisteredAtDelete { get; } = [];
        public int MessageReads { get; private set; }
        public bool FailDeletes { get; set; }

        public void Add(ulong id, double? lastMessage, double? archived = null, bool pinned = false) =>
            Posts.Add(id, (new ForumPost(id, pinned, archived is { } a ? Ago(a) : null), lastMessage is { } m ? IdAt(m) : null));

        public Task<IReadOnlyCollection<ForumPost>> ReadActiveAsync(CancellationToken cancel) =>
            Task.FromResult<IReadOnlyCollection<ForumPost>>(Posts.Values.Select(p => p.Post).Where(p => p.ArchivedAt == null).ToList());

        public Task<IReadOnlyCollection<ForumPost>> ReadArchivedAsync(DateTimeOffset before, CancellationToken cancel) =>
            Task.FromResult<IReadOnlyCollection<ForumPost>>(Posts.Values.Select(p => p.Post)
                .Where(p => p.ArchivedAt < before).OrderByDescending(p => p.ArchivedAt).Take(100).ToList());

        public Task<ulong?> NewestMessageIdAsync(ulong postId, CancellationToken cancel)
        {
            MessageReads++;
            return Task.FromResult(Posts[postId].Newest);
        }

        public Task DeleteAsync(ulong postId, CancellationToken cancel)
        {
            RegisteredAtDelete.Add(isRegistered(postId));
            if (FailDeletes)
                throw new InvalidOperationException("Discord said no");
            Posts.Remove(postId);
            return Task.CompletedTask;
        }
    }
}
