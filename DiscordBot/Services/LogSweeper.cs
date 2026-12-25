using DiscordBot.Services.Moderation;

namespace DiscordBot.Services.Logging;

/// <summary>What the sweep needs to know about a message. Its age comes from the ID.</summary>
internal readonly record struct SweepMessage(ulong Id, ulong AuthorId, bool IsPinned);

/// <summary>A channel to sweep, so the tests don't need Discord.</summary>
internal interface ISweepChannel
{
    string Name { get; }

    /// <summary>A page of the newest messages before <paramref name="beforeId"/>, empty when there are none left.</summary>
    Task<IReadOnlyCollection<SweepMessage>> ReadBeforeAsync(ulong beforeId, CancellationToken cancel);

    /// <summary>Deletes a message. One that is already gone is not an error.</summary>
    Task DeleteAsync(ulong messageId, CancellationToken cancel);
}

/// <summary>One channel of a sweep. In a dry run <see cref="Count"/> is everything found since the start, as none of it goes away.</summary>
internal sealed record SweepChannelResult(string Name, int Count, int Failed, bool MoreWaiting, string? Error);

/// <summary>
/// Deletes the bot's own messages from its log channels once they are older than the retention period. A message ID holds
/// its creation time, so nothing about posted messages is stored: the first run reads each channel's whole history backwards
/// from the cutoff, later runs only what expired since. What a run leaves (at the limit, or after a failure) is
/// kept as ID ranges for the next one.
/// </summary>
internal sealed class LogSweeper(
    IEnumerable<ISweepChannel> channels,
    ulong botId,
    BotDeletionRegistry botDeletions,
    TimeSpan retention,
    int maxDeletesPerRun,
    bool dryRun,
    TimeSpan pauseBetweenDeletes,
    TimeProvider time)
{
    // Repeated failures mean something is wrong with the channel or Discord, not with one message.
    internal const int MaxFailuresInARow = 3;

    /// <summary>Message IDs still to check: <see cref="From"/> up to but not including <see cref="Before"/>.</summary>
    private readonly record struct IdRange(ulong From, ulong Before);

    private sealed class ChannelState(ISweepChannel channel)
    {
        public ISweepChannel Channel { get; } = channel;
        public ulong QueuedUpTo { get; set; }
        public List<IdRange> Ranges { get; } = [];
        public List<ulong> RetryNextRun { get; } = [];
        public int Count { get; set; }
        public int Attempts { get; set; }
        public int Failed { get; set; }
        public int FailuresInARow { get; set; }
        public string? Error { get; set; }
    }

    private readonly List<ChannelState> _states = channels.Select(c => new ChannelState(c)).ToList();

    /// <summary>Only messages this bot wrote, that aren't pinned and were posted before <paramref name="cutoff"/>.</summary>
    internal static bool ShouldDelete(SweepMessage message, ulong botId, DateTimeOffset cutoff) =>
        botId != 0
        && message.AuthorId == botId
        && !message.IsPinned
        && SnowflakeUtils.FromSnowflake(message.Id) < cutoff;

    public async Task<IReadOnlyList<SweepChannelResult>> RunAsync(CancellationToken cancel)
    {
        var cutoff = time.GetUtcNow() - retention;
        foreach (var state in _states)
            StartRun(state, SnowflakeUtils.ToSnowflake(cutoff));

        // Each channel gets a share of the limit, so a long history in one doesn't hold up the others.
        // What a channel doesn't use goes to the rest.
        var remaining = maxDeletesPerRun;
        var active = _states.ToList();
        while (active.Count > 0 && (dryRun || remaining > 0))
        {
            for (var i = active.Count - 1; i >= 0 && (dryRun || remaining > 0); i--)
            {
                var state = active[i];
                var before = state.Attempts;
                // Rounded up; channels are taken from the end, so i + 1 of them still share what remains.
                var share = dryRun ? int.MaxValue : (remaining + i) / (i + 1);
                try
                {
                    await SweepAsync(state, share, cutoff, cancel);
                }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception e)
                {
                    state.Error = e.Message;
                }
                remaining -= state.Attempts - before;
                if (state.Ranges.Count == 0 || state.Error != null)
                    active.RemoveAt(i);
            }
        }

        return _states
            .Select(s => new SweepChannelResult(s.Channel.Name, s.Count, s.Failed, s.Ranges.Count > 0 || s.RetryNextRun.Count > 0, s.Error))
            .ToList();
    }

    private void StartRun(ChannelState state, ulong cutoffId)
    {
        if (!dryRun)
            state.Count = 0;
        state.Attempts = 0;
        state.Failed = 0;
        state.FailuresInARow = 0;
        state.Error = null;

        // What just expired goes first and earlier failures last, so neither waits behind the other.
        if (cutoffId > state.QueuedUpTo)
        {
            state.Ranges.Insert(0, new IdRange(state.QueuedUpTo, cutoffId));
            state.QueuedUpTo = cutoffId;
        }
        state.Ranges.AddRange(state.RetryNextRun.Select(id => new IdRange(id, id + 1)));
        state.RetryNextRun.Clear();
    }

    /// <summary>Works through the channel's ranges until they are done or <paramref name="share"/> deletes were tried.</summary>
    private async Task SweepAsync(ChannelState state, int share, DateTimeOffset cutoff, CancellationToken cancel)
    {
        var stopAt = dryRun ? int.MaxValue : state.Attempts + share;
        while (state.Ranges.Count > 0)
        {
            var range = state.Ranges[0];
            var page = await state.Channel.ReadBeforeAsync(range.Before, cancel);
            foreach (var message in page.Where(m => m.Id >= range.From && m.Id < range.Before).OrderByDescending(m => m.Id))
            {
                if (ShouldDelete(message, botId, cutoff))
                {
                    if (state.Attempts >= stopAt)
                        return;
                    await DeleteAsync(state, message.Id, cancel);
                }
                state.Ranges[0] = range with { Before = message.Id };
                if (state.Error != null)
                    return;
            }

            // The second check also ends a range when a page brings nothing older.
            var oldest = page.Count > 0 ? page.Min(m => m.Id) : 0;
            if (oldest <= range.From || oldest >= range.Before)
                state.Ranges.RemoveAt(0);
        }
    }

    private async Task DeleteAsync(ChannelState state, ulong messageId, CancellationToken cancel)
    {
        if (dryRun)
        {
            state.Count++;
            return;
        }

        state.Attempts++;
        // Just before the delete: a registration doesn't last long enough for a whole run.
        botDeletions.Register([messageId], time.GetUtcNow());
        try
        {
            await state.Channel.DeleteAsync(messageId, cancel);
            state.Count++;
            state.FailuresInARow = 0;
        }
        catch (Exception e) when (!cancel.IsCancellationRequested)
        {
            botDeletions.Unregister(messageId);
            state.RetryNextRun.Add(messageId);
            state.Failed++;
            if (++state.FailuresInARow >= MaxFailuresInARow)
                state.Error = e.Message;
        }
        await Task.Delay(pauseBetweenDeletes, cancel);
    }
}
