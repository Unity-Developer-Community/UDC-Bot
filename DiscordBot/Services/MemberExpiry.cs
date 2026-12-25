using System.Globalization;

namespace DiscordBot.Services;

public enum Membership
{
    /// <summary>No clear answer: an error or a timeout. Never counts as gone.</summary>
    Unknown,
    Member,
    /// <summary>Discord said explicitly that this user is not a member.</summary>
    Gone,
}

public interface IMembershipSource
{
    /// <summary>Every member of the server, or null when the bot can't be sure that the list is complete.</summary>
    IReadOnlySet<ulong>? CompleteMemberList();
    Task<Membership> LookUpAsync(ulong userId, CancellationToken cancel);
}

/// <param name="Marked">People newly found to have left.</param>
/// <param name="Returned">People who had left and are back.</param>
/// <param name="Due">People who left longer ago than the retention period, before this run erased any.</param>
/// <param name="Erased">Always 0 in a dry run.</param>
/// <param name="LookedUp">Lookups one at a time, because there was no complete member list. Null when there was.</param>
/// <param name="Failed">Lookups without a clear answer and erasures that failed; they are tried again another day.</param>
/// <param name="StoppedEarly">Too many failures in a row.</param>
public sealed record ExpiryResult(int Marked, int Returned, int Due, int Erased, int? LookedUp, int Failed, bool StoppedEarly);

/// <summary>
/// One run of the member data expiry: finds people the bot has data about who are no longer in the server, and erases them
/// once they have been gone for <paramref name="keepFor"/>. Erasing can't be undone, so each person is looked up right before it.
/// </summary>
/// <param name="maxLookups">Limit for finding who left without a member list, and again for the lookups before erasing.</param>
public sealed class MemberExpiry(IMemberDataRepo data, IMembershipSource members, Func<IReadOnlySet<ulong>> idsOutsideDatabase,
    Func<ulong, Task> erase, TimeSpan keepFor, int maxLookups, bool dryRun, TimeSpan pauseBetweenLookups, TimeProvider time)
{
    public const int MaxFailuresInARow = 20;

    private int _marked, _returned, _erased, _failed, _failuresInARow;
    private int? _lookedUp;

    public async Task<ExpiryResult> RunAsync(CancellationToken cancel)
    {
        (_marked, _returned, _erased, _failed, _failuresInARow, _lookedUp) = (0, 0, 0, 0, 0, null);

        var departures = await DeparturesAsync();
        var stored = Parse(await data.GetStoredIds()).Union(idsOutsideDatabase()).ToHashSet();

        if (members.CompleteMemberList() is { } list)
            await CompareAsync(list, stored, departures);
        else
            await LookUpStoredAsync(stored, departures, cancel);

        var cutoff = time.GetUtcNow() - keepFor;
        var due = (await DeparturesAsync()).Where(d => d.Value <= cutoff).OrderBy(d => d.Value).Select(d => d.Key).ToList();
        if (!dryRun)
            await EraseAsync(due, cancel);

        return new ExpiryResult(_marked, _returned, due.Count, _erased, _lookedUp, _failed, TooManyFailures);
    }

    private bool TooManyFailures => _failuresInARow >= MaxFailuresInARow;

    private async Task CompareAsync(IReadOnlySet<ulong> list, HashSet<ulong> stored, Dictionary<ulong, DateTimeOffset> departures)
    {
        var missing = stored.Where(id => !list.Contains(id) && !departures.ContainsKey(id)).ToList();
        var back = departures.Keys.Where(list.Contains).ToList();
        await MarkAsync(missing);
        await ClearAsync(back);
    }

    /// <summary>In ID order, from where the last run stopped, which may have been before a restart.</summary>
    private async Task LookUpStoredAsync(HashSet<ulong> stored, Dictionary<ulong, DateTimeOffset> departures, CancellationToken cancel)
    {
        var last = ulong.TryParse(await data.GetLastCheckedId(), out var cursor) ? cursor : 0;
        var ids = stored.Union(departures.Keys).OrderBy(id => id <= last).ThenBy(id => id).Take(maxLookups);

        _lookedUp = 0;
        foreach (var id in ids)
        {
            if (TooManyFailures)
                return;
            _lookedUp++;

            var membership = await LookUpAsync(id, cancel);
            if (membership != Membership.Unknown)
                _failuresInARow = 0;
            if (membership == Membership.Gone && !departures.ContainsKey(id))
                await MarkAsync([id]);
            else if (membership == Membership.Member && departures.ContainsKey(id))
                await ClearAsync([id]);
            await data.SetLastCheckedId(Text(id));
        }
    }

    private async Task EraseAsync(IReadOnlyList<ulong> due, CancellationToken cancel)
    {
        foreach (var id in due.Take(maxLookups))
        {
            if (TooManyFailures)
                return;

            switch (await LookUpAsync(id, cancel))
            {
                case Membership.Member:
                    await ClearAsync([id]);
                    _failuresInARow = 0;
                    break;
                case Membership.Gone:
                    try
                    {
                        await erase(id);
                        _erased++;
                        _failuresInARow = 0;
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        CountFailure();
                        LoggingService.LogToConsole($"[{nameof(MemberExpiry)}] Couldn't erase someone's data: {e.Message}", ExtendedLogSeverity.Error);
                    }
                    break;
            }
        }
    }

    private async Task<Membership> LookUpAsync(ulong id, CancellationToken cancel)
    {
        await Task.Delay(pauseBetweenLookups, cancel);
        var membership = await members.LookUpAsync(id, cancel);
        if (membership == Membership.Unknown)
            CountFailure();
        return membership;
    }

    private void CountFailure()
    {
        _failed++;
        _failuresInARow++;
    }

    private async Task MarkAsync(IReadOnlyCollection<ulong> ids)
    {
        if (ids.Count == 0)
            return;
        await data.MarkMissing(string.Join(',', ids.Select(Text)), time.GetUtcNow().UtcDateTime);
        _marked += ids.Count;
    }

    private async Task ClearAsync(IReadOnlyCollection<ulong> ids)
    {
        if (ids.Count == 0)
            return;
        await data.ClearDepartures(string.Join(',', ids.Select(Text)));
        _returned += ids.Count;
    }

    private async Task<Dictionary<ulong, DateTimeOffset>> DeparturesAsync() =>
        (await data.GetDepartures()).Where(d => ulong.TryParse(d.UserID, out _))
        .ToDictionary(d => ulong.Parse(d.UserID, CultureInfo.InvariantCulture), d => new DateTimeOffset(DateTime.SpecifyKind(d.LeftAt, DateTimeKind.Utc)));

    /// <summary>Blanked and malformed IDs belong to nobody.</summary>
    private static IEnumerable<ulong> Parse(IEnumerable<string?> ids)
    {
        foreach (var text in ids)
        {
            if (ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id != 0)
                yield return id;
        }
    }

    private static string Text(ulong id) => id.ToString(CultureInfo.InvariantCulture);
}
