using System.Reflection;
using Discord;
using Discord.Interactions;
using Discord.Rest;
using Discord.WebSocket;
using DiscordBot.Domain;
using DiscordBot.Extensions;
using DiscordBot.Modules;
using DiscordBot.Services;
using DiscordBot.Services.Fun.Casino;
using DiscordBot.Services.Logging;
using DiscordBot.Services.Profiles;
using DiscordBot.Services.Server;
using DiscordBot.Settings;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json.Linq;

namespace DiscordBot.Tests.Services;

/// <summary>Needs Docker. Each test uses its own members, so the tests share one database.</summary>
public class PrivacyServiceTests : IClassFixture<CasinoDatabaseFixture>
{
    private static long _nextId = 100_000_000_000_000_000;

    private readonly CasinoDatabaseFixture _db;
    private readonly FakeStore _store = new();
    private readonly RecordingLog _log = new();
    private readonly PrivacyService _privacy;

    public PrivacyServiceTests(CasinoDatabaseFixture db)
    {
        _db = db;
        _privacy = new PrivacyService(db.Database, [_store], _log);
    }

    private IMemberDataRepo Data => _db.Database.MemberDataQuery;
    private IServerUserRepo Users => _db.Database.Query!;
    private IBadgeRepo Badges => _db.Database.BadgeQuery!;

    private static ulong NewId() => (ulong)Interlocked.Increment(ref _nextId);

    private async Task<DateTime?> Departure(ulong id) => (await Data.GetDepartures()).SingleOrDefault(d => d.UserID == id.ToString())?.LeftAt;

    private async Task<int> NewBadge(string title) =>
        (await Badges.CreateBadge(new Badge { Title = title, Description = "For testing", CreatedAt = DateTime.UtcNow })).Id;

    private Task Award(ulong to, int badge, ulong by) => Badges.AssignBadgeToUser(new UserBadge
        { UserID = to.ToString(), BadgeId = badge, AwardedAt = DateTime.UtcNow, AwardedBy = by.ToString() });

    #region Erase

    [Fact]
    public async Task Erase_StartsTheGiftLimitAgain()
    {
        ulong gone = NewId(), friend = NewId();
        var casino = _db.CasinoWithDefaults();
        var created = DateTime.UtcNow.AddDays(-31);
        await _db.Database.CasinoQuery!.InsertCasinoUser(new CasinoUser
            { UserID = gone.ToString(), Tokens = 100, CreatedAt = created, UpdatedAt = created, LastDailyReward = created });
        Assert.Equal(GiftResult.Sent, await casino.TransferTokens(gone.ToString(), friend.ToString(), 10));

        await _privacy.EraseOnRequestAsync(gone);

        Assert.Equal(GiftResult.AccountTooNew, await casino.TransferTokens(gone.ToString(), friend.ToString(), 10));
    }

    [Fact]
    public async Task Erase_RemovesOwnRows_AndKeepsTheOtherPartysHistoryWithoutTheId()
    {
        ulong gone = NewId(), friend = NewId();
        string goneId = gone.ToString(), friendId = friend.ToString();
        await Users.IncrementKarma(goneId);
        await Users.IncrementKarma(friendId);
        await _db.Casino.TransferTokens(goneId, friendId, 100);
        await _db.Casino.TransferTokens(friendId, goneId, 30);
        await _db.Casino.UpdateUserTokens(friendId, 5, TransactionKind.Admin, new() { ["admin"] = goneId, ["action"] = "add" });
        var badge = await NewBadge("Erase");
        await Award(gone, badge, friend);
        await Award(friend, badge, gone);
        var friendBefore = await _db.Casino.GetUserTransactionHistory(friendId, 50);
        var friendBalance = (await _db.Casino.GetOrCreateCasinoUser(friendId)).Tokens;
        _store.Entries[gone] = "note";
        _store.Entries[friend] = "note";

        var erased = await _privacy.EraseAsync(gone);

        Assert.Equal((1, 1, 3, 1, 3, 1), (erased.Rows.Profiles, erased.Rows.CasinoAccounts, erased.Rows.Transactions, erased.Rows.Badges,
            erased.Rows.NamedInTransactions, erased.Rows.NamedInBadges));
        Assert.Equal(1, erased.Entries["Notes"]);
        Assert.DoesNotContain(goneId, await Data.GetStoredIds());
        Assert.Equal([friend], _store.Entries.Keys);

        // The friend keeps everything except who the other party was.
        var friendAfter = await _db.Casino.GetUserTransactionHistory(friendId, 50);
        Assert.Equal(friendBefore.Select(t => (t.Id, t.Amount, t.TransactionType, t.CreatedAt)), friendAfter.Select(t => (t.Id, t.Amount, t.TransactionType, t.CreatedAt)));
        Assert.DoesNotContain(friendAfter, t => t.Description?.Contains(goneId) == true);
        Assert.Equal("add", friendAfter.Single(t => t.Kind == TransactionKind.Admin).Details!["action"]);
        Assert.Equal(friendBalance, (await _db.Casino.GetOrCreateCasinoUser(friendId)).Tokens);
        Assert.Equal(1, await Users.GetKarma(friendId));
        Assert.Equal("", Assert.Single(await Badges.GetUserBadges(friendId)).AwardedBy);

        // The history commands still show those rows.
        var formatter = new TransactionFormatter();
        Assert.Contains(friendAfter, t => formatter.Format(t, null!).title == "Gift Received");
        Assert.Contains(friendAfter, t => formatter.Format(t, null!).title == "Gift Sent");
        Assert.Contains(friendAfter, t => formatter.Format(t, null!).title == "Tokens Added");
    }

    [Fact]
    public async Task Erase_BlanksTheIdInOldRows_ButNotInALongerNumber()
    {
        ulong gone = NewId(), other = NewId();
        async Task Insert(string? target, string text) => await _db.Database.CasinoQuery!.InsertTransaction(new TokenTransaction
        {
            UserID = other.ToString(), TargetUserID = target, Kind = TransactionKind.Gift, Amount = 1, CreatedAt = DateTime.UtcNow, Details = new() { ["text"] = text },
        });
        await Insert(gone.ToString(), "old gift");
        await Insert(null, $"Gift from <@{gone}>");
        await Insert(null, $"{gone}0 and 1{gone}");

        var erased = await _privacy.EraseAsync(gone);

        Assert.Equal(2, erased.Rows.NamedInTransactions);
        var rows = await Data.GetAllTransactions(other.ToString());
        Assert.Equal(["old gift", "Gift from <@>", $"{gone}0 and 1{gone}"], rows.Select(t => t.Details!["text"]));
        Assert.All(rows, t => Assert.Null(t.TargetUserID));
    }

    [Fact]
    public async Task Erase_WithNothingStored_ReportsNothing()
    {
        var erased = await _privacy.EraseAsync(NewId());
        Assert.True(erased.Nothing);
    }

    [Fact]
    public async Task EraseOnRequest_LeavesNoTraceOfWhoAsked()
    {
        var id = NewId();
        await Users.IncrementKarma(id.ToString());

        Assert.False((await _privacy.EraseOnRequestAsync(id)).Nothing);

        Assert.DoesNotContain(id.ToString(), Assert.Single(_log.Lines));
    }

    [Fact]
    public void Summary_ListsWhatWasDeleted()
    {
        var erased = new ErasedData(new ErasedRows { Profiles = 1, CasinoAccounts = 1, Transactions = 1200, Badges = 1, NamedInTransactions = 2 },
            new Dictionary<string, int> { [ReminderService.StoreName] = 2 });
        Assert.Equal($"your profile (XP, level, karma, city, birthday), your casino balance, {1200:N0} casino transactions, 1 badge, " +
                     "2 mentions of you in other members' history, 2 reminders", PrivacyService.Summary(erased));
    }

    [Fact]
    public void Summary_IsNeverEmpty()
    {
        var erased = new ErasedData(new ErasedRows(), new Dictionary<string, int> { ["Notes"] = 1 });

        Assert.False(erased.Nothing);
        Assert.Equal("your data", PrivacyService.Summary(erased));
    }

    // As when a delete failed after the database rows, and the member runs it again.
    [Fact]
    public async Task Erase_OfOnlyACachedCity_ReportsNothing_AndForgetsIt()
    {
        var user = DispatchProxy.Create<IUser, ReminderServiceTests.FakeUser>();
        ((ReminderServiceTests.FakeUser)(object)user).Set(NewId(), false);
        var cities = new UserExtendedService(_db.Database);
        await cities.SetUserDefaultCity(user, "Brisbane");
        // The database part is done, the cache is not.
        await Data.EraseMember(user.Id.ToString());
        var privacy = new PrivacyService(_db.Database, [cities], _log);

        var erased = await privacy.EraseAsync(user.Id);

        Assert.True(erased.Nothing);
        Assert.False(await cities.DoesUserHaveDefaultCity(user));
    }

    #endregion

    #region Export

    [Fact]
    public async Task Export_HasEverythingAboutTheMember_AndNobodyElsesRows()
    {
        ulong me = NewId(), friend = NewId();
        string myId = me.ToString(), friendId = friend.ToString();
        await Users.IncrementKarma(myId);
        await Users.UpdateDefaultCity(myId, "Brisbane");
        await _db.Casino.TransferTokens(friendId, myId, 25);
        var badge = await NewBadge("Export");
        await Award(me, badge, friend);
        await Award(friend, badge, me);
        _store.Entries[me] = "mine";
        _store.Entries[friend] = "theirs";

        var json = JObject.Parse(await _privacy.ExportAsync(me));

        Assert.Equal(myId, (string?)json["UserId"]);
        Assert.Equal((1, "Brisbane"), ((int)json["Profile"]!["Karma"]!, (string?)json["Profile"]!["DefaultCity"]));
        Assert.Equal((await _db.Casino.GetOrCreateCasinoUser(myId)).Tokens, (long)json["CasinoAccount"]!["Tokens"]!);
        Assert.Equal(2, json["CasinoTransactions"]!.Count());
        Assert.Equal("Export", (string?)Assert.Single(json["Badges"]!)["Title"]);
        Assert.Equal(-25, (long)Assert.Single(json["OthersCasinoTransactionsNamingYou"]!)["Amount"]!);
        Assert.Equal("Export", (string?)Assert.Single(json["BadgesYouAwarded"]!)["BadgeTitle"]);
        Assert.Equal("mine", (string?)json["Notes"]);
        // The friend shows up once: as the sender in the member's own history.
        Assert.Equal(2, json.ToString().Split(friendId).Length);
    }

    [Fact]
    public async Task Export_WithNothingStored_Works()
    {
        var json = JObject.Parse(await _privacy.ExportAsync(NewId()));
        Assert.Equal(JTokenType.Null, json["Profile"]!.Type);
        Assert.Empty(json["CasinoTransactions"]!);
    }

    #endregion

    #region First activity

    [Fact]
    public async Task Karma_CountsWithoutARow()
    {
        string receiver = NewId().ToString(), giver = NewId().ToString();
        Assert.Null(await Users.GetUser(receiver));

        await Users.IncrementKarma(receiver);
        await Users.IncrementKarma(receiver);
        await Users.IncrementKarmaGiven(giver);
        await Users.IncrementKarmaGiven(giver);

        var user = await Users.GetUser(receiver);
        Assert.Equal((2, 2, 2, 2, 0), (user.Karma, user.KarmaWeekly, user.KarmaMonthly, user.KarmaYearly, user.KarmaGiven));
        user = await Users.GetUser(giver);
        Assert.Equal((0, 2), (user.Karma, user.KarmaGiven));
    }

    [Fact]
    public async Task InsertUser_ReturnsTheExistingRow()
    {
        var id = NewId().ToString();
        await Users.IncrementKarma(id);
        Assert.Equal(1, (await Users.InsertUser(new ServerUser { UserID = id })).Karma);
    }

    #endregion

    #region Departures

    [Fact]
    public async Task Leaving_IsOnlyRecordedForPeopleWithData_RejoiningClearsIt()
    {
        ulong stored = NewId(), casinoOnly = NewId(), outside = NewId(), nothing = NewId();
        await Users.IncrementKarma(stored.ToString());
        await _db.Casino.GetOrCreateCasinoUser(casinoOnly.ToString());
        _store.Entries[outside] = "note";
        using var cts = new CancellationTokenSource();
        var service = new MemberRetentionService(new DiscordSocketClient(), new GatewayAccess(IntentState.On, IntentState.On),
            new BotSettings(), _db.Database, _privacy, _log, null!, cts);

        foreach (var id in new[] { stored, casinoOnly, outside, nothing })
            await service.OnLeftAsync(id);

        Assert.InRange((await Departure(stored))!.Value, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddSeconds(5));
        Assert.NotNull(await Departure(casinoOnly));
        Assert.NotNull(await Departure(outside));
        Assert.Null(await Departure(nothing));

        await service.OnJoinedAsync(stored);
        Assert.Null(await Departure(stored));
    }

    [Fact]
    public async Task MarkingAsMissing_KeepsTheDate_LeavingAgainMovesIt()
    {
        var id = NewId();
        await Users.IncrementKarma(id.ToString());
        DateTime first = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), later = first.AddDays(10);

        await Data.MarkMissing($"{id},{NewId()}", first);
        await Data.MarkMissing(id.ToString(), later);
        Assert.Equal(first, await Departure(id));

        await Data.RecordDeparture(id.ToString(), later, false);
        Assert.Equal(later, await Departure(id));
        await Data.ClearDepartures($"{id},5");
        Assert.Null(await Departure(id));
    }

    [Fact]
    public async Task StoredIds_IncludePeopleOnlyNamedByOthers()
    {
        ulong member = NewId(), admin = NewId(), awarder = NewId(), target = NewId();
        await _db.Casino.UpdateUserTokens(member.ToString(), 5, TransactionKind.Admin, new() { ["admin"] = admin.ToString(), ["action"] = "add" });
        await _db.Database.CasinoQuery!.InsertTransaction(new TokenTransaction
            { UserID = member.ToString(), TargetUserID = target.ToString(), Kind = TransactionKind.Gift, CreatedAt = DateTime.UtcNow });
        await Award(member, await NewBadge("Stored"), awarder);

        var ids = await Data.GetStoredIds();

        foreach (var id in new[] { member, admin, awarder, target })
            Assert.Contains(id.ToString(), ids);
    }

    [Fact]
    public async Task Expiry_ErasesFromTheDatabase()
    {
        ulong gone = NewId(), stays = NewId();
        await Users.IncrementKarma(gone.ToString());
        await Users.IncrementKarma(stays.ToString());
        await Data.RecordDeparture(gone.ToString(), DateTime.UtcNow.AddDays(-31), false);
        // Everyone else in the shared database counts as a member.
        var members = (await Data.GetStoredIds()).Where(id => ulong.TryParse(id, out _)).Select(id => ulong.Parse(id!)).Where(id => id != gone).ToHashSet();

        var result = await new MemberExpiry(Data, new Only(members, gone), _privacy.IdsOutsideDatabase, _privacy.EraseAsync,
            TimeSpan.FromDays(30), 10, dryRun: false, TimeSpan.Zero, TimeProvider.System).RunAsync(default);

        Assert.Equal(1, result.Erased);
        Assert.Null(await Users.GetUser(gone.ToString()));
        Assert.Null(await Departure(gone));
        Assert.NotNull(await Users.GetUser(stays.ToString()));
    }

    #endregion

    #region Reminders and the command

    [Theory]
    [InlineData(30, true)]
    [InlineData(0, false)]
    public void DeleteWarning_MentionsTheGiftLimitWhenThereIsOne(int days, bool mentioned)
    {
        var warning = PrivacySlashModule.DeleteWarning(new BotSettings { Casino = { GiftMinAccountAgeDays = days } });

        Assert.Equal(mentioned, warning.Description.Contains($"can't gift tokens for its first {days} days"));
    }

    [Fact]
    public async Task Reminders_AreExportedAndErasedFromTheFile()
    {
        var folder = Directory.CreateTempSubdirectory("udc-reminders-");
        using var cts = new CancellationTokenSource();
        // Before the service starts, so that its loop never saves while the folder is deleted. Erasing saves by itself.
        cts.Cancel();
        try
        {
            var settings = new BotSettings { ServerRootPath = folder.FullName };
            var service = new ReminderService(new DiscordSocketClient(), _log, settings, cts);
            var when = DateTime.Now.AddDays(1);
            service.AddReminder(new ReminderItem { UserId = 1, Message = "mine", When = when });
            service.AddReminder(new ReminderItem { UserId = 2, Message = "theirs", When = when });
            IMemberDataStore store = service;

            Assert.Equal([1ul, 2ul], store.MemberIds().Order());
            Assert.Equal("mine", Assert.Single(Assert.IsAssignableFrom<IEnumerable<ReminderItem>>(store.Export(1))).Message);
            Assert.Null(store.Export(3));
            Assert.Equal(1, store.Erase(1));

            var file = await File.ReadAllTextAsync(Path.Combine(folder.FullName, "reminders.json"));
            Assert.DoesNotContain("mine", file);
            Assert.Contains("theirs", file);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void ProfileCardFolder_IsCreatedAndEmptied()
    {
        var root = Directory.CreateTempSubdirectory("udc-cards-");
        try
        {
            ProfileCardService.PrepareFolder(root.FullName);
            var folder = Path.Combine(root.FullName, "images", "profiles");
            File.WriteAllText(Path.Combine(folder, "ada-profile.png"), "");
            File.WriteAllText(Path.Combine(folder, "keep.txt"), "");

            ProfileCardService.PrepareFolder(root.FullName);

            Assert.Equal("keep.txt", Path.GetFileName(Assert.Single(Directory.GetFiles(folder))));
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task Command_Registers()
    {
        using var interactions = new InteractionService(new DiscordRestClient());
        await using var services = new ServiceCollection()
            .AddSingleton(_privacy).AddSingleton(_db.Settings).AddSingleton<ILoggingService>(_log).BuildServiceProvider();

        var module = await interactions.AddModuleAsync<PrivacySlashModule>(services);

        Assert.Equal(["delete", "export", "info"], module.SlashCommands.Select(c => c.Name).Order());
        Assert.Equal(["privacy_cancel:*", "privacy_delete:*"], module.ComponentCommands.Select(c => c.Name).Order());
        Assert.All(module.ComponentCommands, c => Assert.True(c.IgnoreGroupNames));
    }

    [Theory]
    [InlineData("42", 42, true)]
    [InlineData("42", 43, false)]
    [InlineData("", 0, false)]
    public void DeleteButton_IsOnlyForItsOwner(string ownerId, ulong clicker, bool allowed) =>
        Assert.Equal(allowed, PrivacySlashModule.IsOwner(ownerId, clicker));

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, false)]
    public void Info_OnlyPromisesDeletionThatIsOn(bool enabled, bool dryRun, bool promised)
    {
        var settings = new BotSettings { MemberDataRetention = new() { Enabled = enabled, DryRun = dryRun }, LogRetention = new() { Enabled = enabled, DryRun = dryRun } };
        var embed = PrivacySlashModule.InfoEmbed(settings);

        Assert.Equal(promised, embed.Fields.Single(f => f.Name == "If you leave").Value.Contains("is deleted 30 days after"));
        Assert.Equal(promised, embed.Fields.Single(f => f.Name == "Logs").Value.Contains("They are deleted after 30 days"));
        Assert.Contains(PrivacyService.PolicyUrl, embed.Description);
    }

    #endregion

    /// <summary>Knows who is a member; the one who is gone gets an explicit answer.</summary>
    private sealed class Only(HashSet<ulong> members, ulong gone) : IMembershipSource
    {
        public IReadOnlySet<ulong>? CompleteMemberList() => members;
        public Task<Membership> LookUpAsync(ulong userId, CancellationToken cancel) =>
            Task.FromResult(userId == gone ? Membership.Gone : Membership.Member);
    }

    private sealed class FakeStore : IMemberDataStore
    {
        public Dictionary<ulong, string> Entries { get; } = [];
        public string ExportName => "Notes";
        public IReadOnlyCollection<ulong> MemberIds() => Entries.Keys;
        public object? Export(ulong userId) => Entries.GetValueOrDefault(userId);
        public int Erase(ulong userId) => Entries.Remove(userId) ? 1 : 0;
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
}
