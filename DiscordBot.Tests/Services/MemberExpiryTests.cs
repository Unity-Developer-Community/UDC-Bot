using DiscordBot.Domain;
using DiscordBot.Extensions;
using DiscordBot.Services;
using DiscordBot.Settings;

namespace DiscordBot.Tests.Services;

public class MemberExpiryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    private readonly FixedTime _time = new() { Now = Now };
    private readonly FakeData _data = new();
    private readonly FakeMembers _members = new();
    private readonly HashSet<ulong> _outside = [];
    private readonly List<ulong> _erased = [];
    private Exception? _eraseError;

    private Task<ExpiryResult> Run(bool dryRun = false, int max = 1000) => new MemberExpiry(_data, _members, () => _outside, id =>
    {
        if (_eraseError != null)
            throw _eraseError;
        _erased.Add(id);
        _data.Stored.Remove(id.ToString());
        _data.Departures.Remove(id.ToString());
        return Task.CompletedTask;
    }, TimeSpan.FromDays(30), max, dryRun, TimeSpan.Zero, _time).RunAsync(default);

    private void Left(ulong id, double daysAgo) => _data.Departures[id.ToString()] = Now.AddDays(-daysAgo).UtcDateTime;

    #region With the complete member list

    [Fact]
    public async Task List_MarksTheMissingToday_ErasesNothingYet()
    {
        _data.Store(1, 2, 3);
        _outside.Add(4);
        _members.List = [1, 99];

        var result = await Run();

        Assert.Equal(["2", "3", "4"], _data.Departures.Keys.Order());
        Assert.All(_data.Departures.Values, d => Assert.Equal(Now.UtcDateTime, d));
        Assert.Equal((3, 0, 0, 0), (result.Marked, result.Due, result.Erased, _erased.Count));
        Assert.Null(result.LookedUp);
        Assert.Empty(_members.LookedUp);
    }

    [Fact]
    public async Task List_KeepsAnEarlierDate_ClearsWhoIsBack()
    {
        _data.Store(1, 2);
        Left(1, 40);
        Left(2, 10);
        _members.List = [1];

        var result = await Run();

        Assert.Equal("2", Assert.Single(_data.Departures.Keys));
        Assert.Equal(Now.AddDays(-10).UtcDateTime, _data.Departures["2"]);
        Assert.Equal((0, 1, 0), (result.Marked, result.Returned, result.Erased));
        Assert.Empty(_erased);
    }

    [Fact]
    public async Task Expired_IsErased_AfterThirtyDaysExactly()
    {
        _data.Store(1, 2);
        Left(1, 30);
        Left(2, 29.99);
        _members.List = [99];
        _members.Set(Membership.Gone, 1, 2);

        var result = await Run();

        Assert.Equal([1ul], _erased);
        Assert.Equal((1, 1), (result.Due, result.Erased));
        Assert.Equal([1ul], _members.LookedUp);
    }

    [Fact]
    public async Task Expired_ButDiscordSaysMember_IsClearedInsteadOfErased()
    {
        // The list missed them, the lookup right before erasing doesn't.
        _data.Store(1);
        Left(1, 31);
        _members.List = [99];
        _members.Set(Membership.Member, 1);

        var result = await Run();

        Assert.Empty(_erased);
        Assert.Empty(_data.Departures);
        Assert.Equal((1, 0), (result.Returned, result.Erased));
    }

    [Fact]
    public async Task Expired_WithoutAClearAnswer_IsKeptForAnotherDay()
    {
        _data.Store(1);
        Left(1, 400);
        _members.List = [99];

        var result = await Run();

        Assert.Empty(_erased);
        Assert.Contains("1", _data.Departures.Keys);
        Assert.Equal((0, 1), (result.Erased, result.Failed));
    }

    #endregion

    #region One at a time: intent off or incomplete list

    [Fact]
    public async Task NoList_OnlyAnExplicitAnswerCountsAsGone()
    {
        _data.Store(1, 2, 3);
        _members.Set(Membership.Member, 1);
        _members.Set(Membership.Gone, 2);
        // 3 gets no clear answer.

        var result = await Run();

        Assert.Equal("2", Assert.Single(_data.Departures.Keys));
        Assert.Equal((1, 3, 1), (result.Marked, result.LookedUp, result.Failed));
    }

    [Fact]
    public async Task NoList_ClearsWhoIsBack_KeepsAnEarlierDate()
    {
        _data.Store(1, 2);
        Left(1, 5);
        Left(2, 5);
        _members.Set(Membership.Member, 1);
        _members.Set(Membership.Gone, 2);

        var result = await Run();

        Assert.Equal(Now.AddDays(-5).UtcDateTime, Assert.Single(_data.Departures).Value);
        Assert.Equal((0, 1), (result.Marked, result.Returned));
    }

    [Fact]
    public async Task NoList_ResumesWhereTheLastRunStopped_ThenStartsOver()
    {
        _data.Store(1, 2, 3, 4, 5);
        _members.Set(Membership.Member, 1, 2, 3, 4, 5);

        await Run(max: 2);
        await Run(max: 2);
        await Run(max: 2);

        Assert.Equal([1, 2, 3, 4, 5, 1], _members.LookedUp);
    }

    [Fact]
    public async Task NoList_LooksEveryoneUpOnce_WhenTheLimitIsHigher()
    {
        _data.Store(1, 2, 3);
        _data.Cursor = "2";
        _members.Set(Membership.Member, 1, 2, 3);

        await Run();

        Assert.Equal([3, 1, 2], _members.LookedUp);
    }

    [Fact]
    public async Task NoList_GoneForThirtyDays_IsErased()
    {
        _data.Store(1);
        _members.Set(Membership.Gone, 1);

        await Run();
        Assert.Empty(_erased);
        _time.Now = Now.AddDays(30);
        await Run();

        Assert.Equal([1ul], _erased);
    }

    [Fact]
    public async Task DiscordDown_StopsAfterFailuresInARow_MarksAndErasesNobody()
    {
        _data.Store(Enumerable.Range(1, 100).Select(i => (ulong)i).ToArray());
        Left(1, 400);

        var result = await Run();

        Assert.Equal(MemberExpiry.MaxFailuresInARow, _members.LookedUp.Count);
        Assert.True(result.StoppedEarly);
        Assert.Equal("1", Assert.Single(_data.Departures.Keys));
        Assert.Empty(_erased);
    }

    #endregion

    [Fact]
    public async Task DryRun_MarksAndCounts_LooksNobodyUpToErase()
    {
        _data.Store(1, 2, 3);
        Left(1, 31);
        Left(2, 32);
        _members.List = [99];
        _members.Set(Membership.Gone, 1, 2, 3);

        var result = await Run(dryRun: true);

        Assert.Empty(_erased);
        Assert.Empty(_members.LookedUp);
        Assert.Equal((1, 2, 0), (result.Marked, result.Due, result.Erased));
        Assert.Equal(3, _data.Departures.Count);
    }

    [Fact]
    public async Task Erasing_StartsWithWhoLeftFirst_UpToTheLimit()
    {
        _data.Store(1, 2, 3);
        Left(1, 31);
        Left(2, 33);
        Left(3, 32);
        _members.List = [99];
        _members.Set(Membership.Gone, 1, 2, 3);

        var result = await Run(max: 2);

        Assert.Equal([2ul, 3ul], _erased);
        Assert.Equal((3, 2), (result.Due, result.Erased));
    }

    [Fact]
    public async Task FailedErasures_AreCounted_AndStopTheRun()
    {
        for (ulong id = 1; id <= 50; id++)
        {
            _data.Store(id);
            Left(id, 31);
            _members.Set(Membership.Gone, id);
        }
        _members.List = [99];
        _eraseError = new InvalidOperationException("the database is down");

        var result = await Run();

        Assert.Equal((0, MemberExpiry.MaxFailuresInARow, true), (result.Erased, result.Failed, result.StoppedEarly));
    }

    [Fact]
    public async Task BlankAndMalformedIds_AreIgnored()
    {
        _data.Stored.UnionWith(["", "admin", "0", "7"]);
        _members.List = [99];

        await Run();

        Assert.Equal("7", Assert.Single(_data.Departures.Keys));
    }

    [Fact]
    public void Line_SaysWhatHappened()
    {
        var on = new MemberDataRetentionSettings { DryRun = false };
        Assert.Equal("Dry run, nothing erased: 12 people left over 30 days ago. 3 newly found to have left, 1 came back.",
            MemberRetentionService.Line(new(3, 1, 12, 0, null, 0, false), new MemberDataRetentionSettings()));
        Assert.Equal("Erased the data of 2 of 12 people who left over 30 days ago. 0 newly found to have left, 0 came back. " +
                     "No complete member list: looked up 40 people one at a time. 20 could not be checked or erased. Stopped early after too many failures in a row.",
            MemberRetentionService.Line(new(0, 0, 12, 2, 40, 20, true), on));
    }

    private sealed class FixedTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; }
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Answers Unknown for everyone it wasn't told about.</summary>
    private sealed class FakeMembers : IMembershipSource
    {
        private readonly Dictionary<ulong, Membership> _answers = [];
        public HashSet<ulong>? List { get; set; }
        public List<ulong> LookedUp { get; } = [];

        public void Set(Membership membership, params ulong[] ids)
        {
            foreach (var id in ids) _answers[id] = membership;
        }

        public IReadOnlySet<ulong>? CompleteMemberList() => List;

        public Task<Membership> LookUpAsync(ulong userId, CancellationToken cancel)
        {
            LookedUp.Add(userId);
            return Task.FromResult(_answers.GetValueOrDefault(userId));
        }
    }

    private sealed class FakeData : IMemberDataRepo
    {
        public HashSet<string?> Stored { get; } = [];
        public Dictionary<string, DateTime> Departures { get; } = [];
        public string Cursor { get; set; } = "0";

        public void Store(params ulong[] ids) => Stored.UnionWith(ids.Select(id => id.ToString()));

        public Task<IList<string?>> GetStoredIds() => Task.FromResult<IList<string?>>(Stored.ToList());
        public Task<IList<MemberDeparture>> GetDepartures() =>
            Task.FromResult<IList<MemberDeparture>>(Departures.Select(d => new MemberDeparture { UserID = d.Key, LeftAt = d.Value }).ToList());

        public Task MarkMissing(string userIds, DateTime leftAt)
        {
            foreach (var id in userIds.Split(',')) Departures.TryAdd(id, leftAt);
            return Task.CompletedTask;
        }

        public Task ClearDepartures(string userIds)
        {
            foreach (var id in userIds.Split(',')) Departures.Remove(id);
            return Task.CompletedTask;
        }

        public Task<string?> GetLastCheckedId() => Task.FromResult<string?>(Cursor);
        public Task SetLastCheckedId(string userId)
        {
            Cursor = userId;
            return Task.CompletedTask;
        }

        public Task RecordDeparture(string userId, DateTime leftAt, bool storedElsewhere) => throw new NotSupportedException();
        public Task<ErasedRows> EraseMember(string userId) => throw new NotSupportedException();
        public Task<IList<TokenTransaction>> GetAllTransactions(string userId) => throw new NotSupportedException();
        public Task<IList<NamedInTransaction>> GetTransactionsNaming(string userId) => throw new NotSupportedException();
        public Task<IList<AwardedBadge>> GetBadgesAwardedBy(string userId) => throw new NotSupportedException();
    }
}
