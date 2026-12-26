using DiscordBot.Services.Logging;
using DiscordBot.Services.Moderation;

namespace DiscordBot.Services.Server;

/// <summary>A channel with temporary messages, so the tests don't need Discord.</summary>
internal interface ITemporaryChannel : ISweepChannel
{
    /// <summary>Deletes 2 to 100 messages at once, none of them two weeks old. Ones that are already gone are not an error.</summary>
    Task BulkDeleteAsync(IReadOnlyCollection<ulong> messageIds, CancellationToken cancel);
}

/// <param name="SlowDeletes">Messages too old for a bulk delete that were tried, which count towards the limit per run.</param>
/// <param name="NoticeMissing">The whole channel was read and the notice, which is old enough to be found, wasn't there.</param>
internal sealed record TemporarySweepResult(int Deleted, int Failed, int SlowDeletes, bool MoreWaiting, bool NoticeMissing, string? Error);

/// <summary>
/// Deletes everyone's messages in a channel once they are older than its retention period, except pinned ones and the bot's
/// notice. A message ID holds its creation time, so nothing is remembered between runs: after the first run little is left
/// before the cutoff, and a run is one read and a bulk delete.
/// </summary>
internal sealed class TemporaryChannelSweeper(BotDeletionRegistry botDeletions, TimeSpan pauseBetweenDeletes, TimeProvider time)
{
    /// <summary>Discord refuses a whole bulk delete when one message is two weeks old. The margin covers a long run.</summary>
    internal static readonly TimeSpan BulkDeleteMaxAge = TimeSpan.FromDays(13.5);

    /// <param name="maxSlowDeletes">How many messages too old for a bulk delete may be deleted one at a time. Only a channel's first runs have any.</param>
    public async Task<TemporarySweepResult> RunAsync(ITemporaryChannel channel, TimeSpan retention, ulong noticeId, int maxSlowDeletes, CancellationToken cancel)
    {
        var now = time.GetUtcNow();
        var cutoffId = SnowflakeUtils.ToSnowflake(now - retention);
        var bulkFromId = SnowflakeUtils.ToSnowflake(now - BulkDeleteMaxAge);
        int deleted = 0, failed = 0, failuresInARow = 0, slowDeletes = 0;
        var noticeSeen = false;
        string? error = null;

        TemporarySweepResult Result(bool finished) =>
            new(deleted, failed, slowDeletes, !finished, finished && noticeId < cutoffId && !noticeSeen, error);

        async Task DeleteOneAsync(ulong id)
        {
            // Just before the delete: a registration doesn't last long enough for a whole run.
            botDeletions.Register([id], time.GetUtcNow());
            try
            {
                await channel.DeleteAsync(id, cancel);
                deleted++;
                failuresInARow = 0;
            }
            catch (Exception e) when (!cancel.IsCancellationRequested)
            {
                botDeletions.Unregister(id);
                failed++;
                if (++failuresInARow >= LogSweeper.MaxFailuresInARow)
                    error = e.Message;
            }
            await Task.Delay(pauseBetweenDeletes, cancel);
        }

        var before = cutoffId;
        while (true)
        {
            var page = (await channel.ReadBeforeAsync(before, cancel)).OrderByDescending(m => m.Id).ToList();
            noticeSeen |= page.Any(m => m.Id == noticeId);

            var expired = page.Where(m => !m.IsPinned && m.Id != noticeId).Select(m => m.Id).ToLookup(id => id >= bulkFromId);
            foreach (var batch in expired[true].Chunk(DiscordSweepChannel.PageSize))
            {
                if (batch.Length == 1)
                {
                    await DeleteOneAsync(batch[0]);
                    if (error != null)
                        return Result(finished: false);
                    continue;
                }

                botDeletions.Register(batch, time.GetUtcNow());
                try
                {
                    await channel.BulkDeleteAsync(batch, cancel);
                    deleted += batch.Length;
                }
                catch (Exception e) when (!cancel.IsCancellationRequested)
                {
                    foreach (var id in batch)
                        botDeletions.Unregister(id);
                    failed += batch.Length;
                    error = e.Message;
                    return Result(finished: false);
                }
            }

            foreach (var id in expired[false])
            {
                if (slowDeletes >= maxSlowDeletes)
                    return Result(finished: false);
                slowDeletes++;
                await DeleteOneAsync(id);
                if (error != null)
                    return Result(finished: false);
            }

            // A short page is the last one, which saves the request that would only say so.
            if (page.Count < DiscordSweepChannel.PageSize || page[^1].Id >= before)
                return Result(finished: true);
            before = page[^1].Id;
        }
    }
}
