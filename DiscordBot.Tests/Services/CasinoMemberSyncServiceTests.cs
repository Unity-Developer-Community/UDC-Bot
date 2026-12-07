using Discord;
using DiscordBot.Domain;
using DiscordBot.Extensions;
using DiscordBot.Services;
using DiscordBot.Services.Fun.Casino;
using DiscordBot.Services.Logging;

namespace DiscordBot.Tests.Services;

/// <summary>Needs Docker: the sync runs over the real casino table, with a fake guild as the member source.</summary>
public class CasinoMemberSyncServiceTests(CasinoDatabaseFixture db) : IClassFixture<CasinoDatabaseFixture>
{
    private ICasinoRepo Repo => db.Database.CasinoQuery!;

    private sealed class FakeMemberSource : ICasinoMemberSource
    {
        public Dictionary<string, string> Members { get; } = [];
        public bool HasFullMemberList { get; set; } = true;
        public event Func<string, string?, Task>? MemberChanged;

        public string? GetDisplayName(string userId) => Members.GetValueOrDefault(userId);

        public Task Raise(string userId, string? displayName) => MemberChanged?.Invoke(userId, displayName) ?? Task.CompletedTask;
    }

    private sealed class RecordingLogging : ILoggingService
    {
        public List<string> Lines { get; } = [];
        public List<LogBehaviour> Behaviours { get; } = [];
        public void LogXp(string channel, string user, float baseXp, float bonusXp, float xpReduce, int totalXp) { }
        public Task<IUserMessage?> LogComponentsToChannel(MessageComponent components, IReadOnlyCollection<FileAttachment>? files = null, LogTopic topic = LogTopic.General) => Task.FromResult<IUserMessage?>(null);

        public Task Log(LogBehaviour behaviour, string message, ExtendedLogSeverity severity = ExtendedLogSeverity.Info, Embed? embed = null)
        {
            Lines.Add(message);
            Behaviours.Add(behaviour);
            return Task.CompletedTask;
        }
    }

    /// <summary>An empty casino table, a service whose own loop never runs, and the source and log it reads and writes.</summary>
    private async Task<(CasinoMemberSyncService Service, FakeMemberSource Source, RecordingLogging Log)> Start()
    {
        await Repo.ClearAllCasinoUsers();
        var source = new FakeMemberSource();
        var log = new RecordingLogging();
        var service = new CasinoMemberSyncService(db.Database, source, log, CancelledShutdown());
        return (service, source, log);
    }

    private static CancellationTokenSource CancelledShutdown()
    {
        var shutdown = new CancellationTokenSource();
        shutdown.Cancel();
        return shutdown;
    }

    private async Task<string> NewAccount()
    {
        var id = Guid.NewGuid().ToString("N");
        await db.Casino.GetOrCreateCasinoUser(id);
        return id;
    }

    private async Task<string?> NameOf(string id) => (await Repo.GetCasinoUser(id)).DisplayName;

    [Fact]
    public async Task AFullPass_NamesEveryAccountOfAMember_AndWritesNothingTwice()
    {
        var (service, source, _) = await Start();
        var first = await NewAccount();
        var second = await NewAccount();
        source.Members[first] = "Ada";
        source.Members[second] = "Grace";

        Assert.Equal(2, await service.SyncAll());
        Assert.Equal("Ada", await NameOf(first));
        Assert.Equal("Grace", await NameOf(second));
        Assert.Equal(0, await service.SyncAll());
    }

    [Fact]
    public async Task AFullPass_PicksUpARenameAndANewAccount()
    {
        var (service, source, _) = await Start();
        var old = await NewAccount();
        source.Members[old] = "Ada";
        await service.SyncAll();

        var added = await NewAccount();
        source.Members[old] = "Ada Lovelace";
        source.Members[added] = "Grace";
        await service.SyncAll();

        Assert.Equal("Ada Lovelace", await NameOf(old));
        Assert.Equal("Grace", await NameOf(added));
    }

    [Fact]
    public async Task AFullPass_EmptiesTheNameOfAMemberWhoLeft()
    {
        var (service, source, _) = await Start();
        var user = await NewAccount();
        source.Members[user] = "Ada";
        await service.SyncAll();

        source.Members.Remove(user);
        await service.SyncAll();

        Assert.Null(await NameOf(user));
    }

    [Fact]
    public async Task AFullPassOverAnIncompleteMemberList_KeepsTheNamesOfMissingMembers_AndStillNamesTheOthers()
    {
        var (service, source, _) = await Start();
        var missing = await NewAccount();
        var present = await NewAccount();
        source.Members[missing] = "Ada";
        await service.SyncAll();

        source.HasFullMemberList = false;
        source.Members.Remove(missing);
        source.Members[present] = "Grace";
        await service.SyncAll();

        Assert.Equal("Ada", await NameOf(missing));
        Assert.Equal("Grace", await NameOf(present));
    }

    [Fact]
    public async Task AJoinOrARename_NamesTheAccountAtOnce()
    {
        var (_, source, _) = await Start();
        var user = await NewAccount();

        await source.Raise(user, "Ada");
        Assert.Equal("Ada", await NameOf(user));

        await source.Raise(user, "Ada Lovelace");
        Assert.Equal("Ada Lovelace", await NameOf(user));
    }

    [Fact]
    public async Task ALeave_EmptiesTheNameAtOnce_OnlyWhenTheMemberListIsComplete()
    {
        var (_, source, _) = await Start();
        var user = await NewAccount();
        await source.Raise(user, "Ada");

        source.HasFullMemberList = false;
        await source.Raise(user, null);
        Assert.Equal("Ada", await NameOf(user));

        source.HasFullMemberList = true;
        await source.Raise(user, null);
        Assert.Null(await NameOf(user));
    }

    [Fact]
    public async Task AnEventThatChangesNothing_WritesNoRow()
    {
        var (_, source, _) = await Start();
        var user = await NewAccount();
        await source.Raise(user, "Ada");
        var written = await RowVersion(user);

        await source.Raise(user, "Ada");
        Assert.Equal(written, await RowVersion(user));

        await source.Raise(user, "Ada Lovelace");
        Assert.NotEqual(written, await RowVersion(user));
    }

    [Fact]
    public async Task AnEventForAMemberWithoutAnAccount_CreatesNothing()
    {
        var (_, source, _) = await Start();
        var stranger = Guid.NewGuid().ToString("N");

        await source.Raise(stranger, "Nobody");

        Assert.Null(await Repo.GetCasinoUser(stranger));
    }

    [Fact]
    public async Task TheLoop_RunsAFullPassAtStart_AndAgainAfterEachInterval()
    {
        await Repo.ClearAllCasinoUsers();
        var source = new FakeMemberSource();
        var user = await NewAccount();
        source.Members[user] = "Ada";
        using var shutdown = new CancellationTokenSource();
        _ = new CasinoMemberSyncService(db.Database, source, new RecordingLogging(), shutdown, TimeSpan.FromMilliseconds(50));

        try
        {
            await WaitFor(async () => await NameOf(user) == "Ada");

            source.Members[user] = "Ada Lovelace"; // no event: only the next pass can notice
            await WaitFor(async () => await NameOf(user) == "Ada Lovelace");
        }
        finally
        {
            shutdown.Cancel();
        }
    }

    [Fact]
    public async Task WithoutTheNameColumn_APassLogsAWarningAndThrowsNothing_AndTheStartupStatementsAddTheColumnKeepingTheRows()
    {
        var (service, source, log) = await Start();
        var user = await NewAccount();
        await db.Casino.SetUserTokens(user, 123, "admin");
        source.Members[user] = "Ada";

        await DropNameColumn();
        try
        {
            Assert.Equal(0, await service.SyncAll());
            Assert.Single(log.Lines, l => l.Contains("Couldn't sync the member names"));
            // The web casino reads the same rows without the column.
            Assert.Equal(123, (await Repo.GetCasinoUser(user)).Tokens);
        }
        finally
        {
            foreach (var statement in CasinoProps.EnsureStatements)
                await ExecuteSql(statement);
        }

        Assert.Equal(123, (await Repo.GetCasinoUser(user)).Tokens);
        Assert.Equal(1, await service.SyncAll());
        Assert.Equal("Ada", await NameOf(user));
    }

    [Fact]
    public async Task OnlyTheSecondFailedPassInARow_IsPostedToTheLogChannel_AndASuccessResetsTheCount()
    {
        var (service, _, log) = await Start();
        await NewAccount();

        await DropNameColumn();
        try
        {
            await service.SyncAll();
            await service.SyncAll();
            await service.SyncAll();
        }
        finally
        {
            foreach (var statement in CasinoProps.EnsureStatements)
                await ExecuteSql(statement);
        }

        Assert.Equal(3, log.Behaviours.Count);
        Assert.DoesNotContain(log.Behaviours.Take(1).Concat(log.Behaviours.Skip(2)), b => b.HasFlag(LogBehaviour.Channel));
        Assert.True(log.Behaviours[1].HasFlag(LogBehaviour.Channel));

        await service.SyncAll(); // succeeds: the count starts again
        await DropNameColumn();
        try
        {
            await service.SyncAll();
        }
        finally
        {
            foreach (var statement in CasinoProps.EnsureStatements)
                await ExecuteSql(statement);
        }
        Assert.False(log.Behaviours[^1].HasFlag(LogBehaviour.Channel));
    }

    /// <summary>The row's <c>xmin</c>, which PostgreSQL changes on every write of the row, even one that stores the same value.</summary>
    private async Task<string> RowVersion(string id)
    {
        await using var connection = new Npgsql.NpgsqlConnection(db.Settings.DbConnectionString);
        await connection.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand($"SELECT xmin::text FROM {CasinoProps.CasinoTableName} WHERE {CasinoProps.UserID} = @id", connection);
        command.Parameters.AddWithValue("id", id);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    private static async Task WaitFor(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "The condition did not hold in time.");
            await Task.Delay(25);
        }
    }

    private Task DropNameColumn() => ExecuteSql($"ALTER TABLE {CasinoProps.CasinoTableName} DROP COLUMN {CasinoProps.DisplayName}");

    private async Task ExecuteSql(string sql)
    {
        await using var connection = new Npgsql.NpgsqlConnection(db.Settings.DbConnectionString);
        await connection.OpenAsync();
        await using var command = new Npgsql.NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
