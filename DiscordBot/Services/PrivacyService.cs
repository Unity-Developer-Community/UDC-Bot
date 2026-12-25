using DiscordBot.Domain;
using Newtonsoft.Json;

namespace DiscordBot.Services;

/// <summary>Member data a service keeps outside the database, in a file or in a cache.</summary>
public interface IMemberDataStore
{
    /// <summary>Its key in the export.</summary>
    string ExportName { get; }
    /// <summary>Everyone it holds data about for longer than a restart.</summary>
    IReadOnlyCollection<ulong> MemberIds();
    /// <summary>What it holds about one member, null when nothing.</summary>
    object? Export(ulong userId);
    /// <returns>How many entries were removed.</returns>
    int Erase(ulong userId);
}

/// <summary>What was erased: database rows, and entries per <see cref="IMemberDataStore.ExportName"/>.</summary>
public sealed record ErasedData(ErasedRows Rows, IReadOnlyDictionary<string, int> Entries)
{
    public bool Nothing => this is { Rows: { Profiles: 0, CasinoAccounts: 0, Transactions: 0, Badges: 0, NamedInTransactions: 0, NamedInBadges: 0 } }
                           && Entries.Values.All(n => n == 0);
}

/// <summary>Exports and erases everything the bot stores about one member, except logs, which expire (<see cref="LogRetentionService"/>).</summary>
public class PrivacyService
{
    public const string PolicyUrl = "https://github.com/Unity-Developer-Community/UDC-Bot/blob/master/PRIVACY.md";

    private const string ServiceName = nameof(PrivacyService);

    private readonly DatabaseService _database;
    private readonly IReadOnlyList<IMemberDataStore> _stores;
    private readonly ILoggingService _logging;

    public PrivacyService(DatabaseService database, IEnumerable<IMemberDataStore> stores, ILoggingService logging)
    {
        _database = database;
        _stores = stores.ToList();
        _logging = logging;
    }

    /// <summary>Everyone with data outside the database.</summary>
    public IReadOnlySet<ulong> IdsOutsideDatabase() => _stores.SelectMany(s => s.MemberIds()).ToHashSet();

    /// <summary>
    /// Erases the member's data and blanks their ID in other members' history. Can't be undone. Throws when a part fails;
    /// running it again finishes the rest.
    /// </summary>
    public async Task<ErasedData> EraseAsync(ulong userId)
    {
        var rows = await _database.MemberDataQuery.EraseMember(userId.ToString());
        return new ErasedData(rows, _stores.ToDictionary(s => s.ExportName, s => s.Erase(userId)));
    }

    /// <summary><see cref="EraseAsync"/> at the member's own request.</summary>
    public async Task<ErasedData> EraseOnRequestAsync(ulong userId)
    {
        var erased = await EraseAsync(userId);
        // Without a name or an ID: the log must not remember who asked.
        await _logging.Log(LogBehaviour.Console | LogBehaviour.File, $"[{ServiceName}] A member deleted their data.");
        return erased;
    }

    /// <summary>Everything stored about the member, as indented JSON. Other members' rows are included without saying whose they are.</summary>
    public async Task<string> ExportAsync(ulong userId)
    {
        var id = userId.ToString();
        var data = _database.MemberDataQuery;
        var users = _database.Query ?? throw new InvalidOperationException("The database is not available");
        var casino = _database.CasinoQuery ?? throw new InvalidOperationException("The database is not available");
        var badges = _database.BadgeQuery ?? throw new InvalidOperationException("The database is not available");

        var departure = (await data.GetDepartures()).FirstOrDefault(d => d.UserID == id);
        var export = new Dictionary<string, object?>
        {
            ["UserId"] = id,
            ["ExportedAt"] = DateTime.UtcNow,
            ["Profile"] = await users.GetUser(id),
            ["CasinoAccount"] = await casino.GetCasinoUser(id),
            ["CasinoTransactions"] = (await data.GetAllTransactions(id)).Select(t => new { t.CreatedAt, t.TransactionType, t.Amount, t.TargetUserID, t.Details }),
            ["Badges"] = (await badges.GetUserBadges(id)).Select(b => new { Title = b.BadgeTitle, Description = b.BadgeDescription, b.AwardedAt }),
            ["OthersCasinoTransactionsNamingYou"] = await data.GetTransactionsNaming(id),
            ["BadgesYouAwarded"] = await data.GetBadgesAwardedBy(id),
            ["LeftServerAt"] = departure?.LeftAt,
        };
        foreach (var store in _stores)
        {
            if (store.Export(userId) is { } entry)
                export[store.ExportName] = entry;
        }
        return JsonConvert.SerializeObject(export, Formatting.Indented);
    }

    /// <summary><c>your profile (XP, level, karma, city, birthday), 2 casino transactions, 1 badge</c></summary>
    internal static string Summary(ErasedData erased)
    {
        var parts = new List<string>();
        void Add(long count, string one, string many)
        {
            if (count > 0) parts.Add($"{count:N0} {(count == 1 ? one : many)}");
        }

        if (erased.Rows.Profiles > 0) parts.Add("your profile (XP, level, karma, city, birthday)");
        if (erased.Rows.CasinoAccounts > 0) parts.Add("your casino balance");
        Add(erased.Rows.Transactions, "casino transaction", "casino transactions");
        Add(erased.Rows.Badges, "badge", "badges");
        Add(erased.Rows.NamedInTransactions + erased.Rows.NamedInBadges, "mention of you in another member's history", "mentions of you in other members' history");
        Add(erased.Entries.GetValueOrDefault(ReminderService.StoreName), "reminder", "reminders");
        // Something that isn't named above: "Deleted: ." must not be the answer.
        return parts.Count > 0 ? string.Join(", ", parts) : "your data";
    }
}
