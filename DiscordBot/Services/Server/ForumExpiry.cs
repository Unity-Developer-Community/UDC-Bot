using DiscordBot.Services.Logging;
using DiscordBot.Services.Moderation;

namespace DiscordBot.Services.Server;

/// <summary>A forum post. Its creation time comes from the ID.</summary>
/// <param name="ArchivedAt">Null while it is active.</param>
internal readonly record struct ForumPost(ulong Id, bool IsPinned, DateTimeOffset? ArchivedAt);

/// <summary>A forum whose posts expire, so the tests don't need Discord.</summary>
internal interface IExpiringForum
{
    Task<IReadOnlyCollection<ForumPost>> ReadActiveAsync(CancellationToken cancel);

    /// <summary>A page of the posts archived before <paramref name="before"/>, last archived first. Empty when there are none left.</summary>
    Task<IReadOnlyCollection<ForumPost>> ReadArchivedAsync(DateTimeOffset before, CancellationToken cancel);

    /// <summary>Null when the post has no messages.</summary>
    Task<ulong?> NewestMessageIdAsync(ulong postId, CancellationToken cancel);

    /// <summary>Deletes a post. One that is already gone is not an error.</summary>
    Task DeleteAsync(ulong postId, CancellationToken cancel);
}

/// <param name="Checked">Posts that needed a request of their own, which count towards the limit per run.</param>
internal sealed record ForumExpiryResult(int Deleted, int Failed, int Checked, bool MoreWaiting, string? Error);

/// <summary>
/// Deletes a forum's posts that nobody wrote in for the retention period, except pinned ones. The newest message is always
/// read just before a delete. When a post was last active is remembered, so a post that is kept isn't read again until it
/// could have expired: one instance belongs to one forum.
/// </summary>
internal sealed class ForumExpiry(BotDeletionRegistry botDeletions, TimeSpan pauseBetweenPosts, TimeProvider time)
{
    /// <summary>
    /// The longest time after which Discord archives a quiet post. One archived later than this after the cutoff was active
    /// after the cutoff, so those pages aren't read.
    /// </summary>
    internal static readonly TimeSpan MaxAutoArchive = TimeSpan.FromDays(7);

    private readonly Dictionary<ulong, DateTimeOffset> _lastActive = [];

    /// <summary>Not pinned, and old enough to have been quiet for the whole period.</summary>
    internal static bool CanExpire(ForumPost post, DateTimeOffset cutoff) =>
        !post.IsPinned && SnowflakeUtils.FromSnowflake(post.Id) < cutoff;

    public async Task<ForumExpiryResult> RunAsync(IExpiringForum forum, TimeSpan retention, int maxChecks, CancellationToken cancel)
    {
        var cutoff = time.GetUtcNow() - retention;
        int deleted = 0, failed = 0, failuresInARow = 0, checks = 0;
        string? error = null;

        // False when the run has to stop.
        async Task<bool> CheckAsync(IEnumerable<ForumPost> posts)
        {
            foreach (var post in posts.Where(p => CanExpire(p, cutoff)))
            {
                if (_lastActive.TryGetValue(post.Id, out var known) && known >= cutoff)
                    continue;
                if (checks >= maxChecks)
                    return false;
                checks++;
                try
                {
                    var active = await forum.NewestMessageIdAsync(post.Id, cancel) is { } newest
                        ? SnowflakeUtils.FromSnowflake(newest)
                        : post.ArchivedAt ?? SnowflakeUtils.FromSnowflake(post.Id);
                    if (active >= cutoff)
                    {
                        _lastActive[post.Id] = active;
                    }
                    else
                    {
                        botDeletions.Register([post.Id], time.GetUtcNow());
                        await forum.DeleteAsync(post.Id, cancel);
                        deleted++;
                    }
                    failuresInARow = 0;
                }
                catch (Exception e) when (!cancel.IsCancellationRequested)
                {
                    botDeletions.Unregister(post.Id);
                    failed++;
                    if (++failuresInARow >= LogSweeper.MaxFailuresInARow)
                    {
                        error = e.Message;
                        return false;
                    }
                }
                await Task.Delay(pauseBetweenPosts, cancel);
            }
            return true;
        }

        async Task<bool> CheckAllAsync()
        {
            if (!await CheckAsync(await forum.ReadActiveAsync(cancel)))
                return false;

            var now = time.GetUtcNow();
            var before = cutoff + MaxAutoArchive < now ? cutoff + MaxAutoArchive : now;
            while (true)
            {
                var page = (await forum.ReadArchivedAsync(before, cancel)).Where(p => p.ArchivedAt < before).ToList();
                if (page.Count == 0)
                    return true;
                if (!await CheckAsync(page))
                    return false;
                before = page.Min(p => p.ArchivedAt!.Value);
            }
        }

        var finished = await CheckAllAsync();
        // Past the cutoff the entry says nothing any more, and the post may be gone.
        foreach (var id in _lastActive.Where(p => p.Value < cutoff).Select(p => p.Key).ToList())
            _lastActive.Remove(id);
        return new ForumExpiryResult(deleted, failed, checks, !finished, error);
    }
}
