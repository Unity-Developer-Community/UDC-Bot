using System.Net;
using System.Text;
using Discord;
using DiscordBot.Domain;
using DiscordBot.Extensions;
using DiscordBot.Services;
using DiscordBot.Services.Fun.Casino;
using DiscordBot.Services.Logging;

namespace CasinoWeb.Tests;

public sealed class FakeTimeProvider(DateTimeOffset start) : TimeProvider
{
    private DateTimeOffset _now = start;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>Plays the parts of Discord's API the casino calls: token exchange, the user's profile and the guild member lookup.</summary>
public sealed class FakeDiscordHandler : HttpMessageHandler
{
    public const string UserId = "4242";
    public const string AccessToken = "access-token-of-4242";

    /// <summary>The Discord account the next login signs in as; a test with several players changes it before each login.</summary>
    public string LoginUserId { get; set; } = UserId;

    public HttpStatusCode MemberStatus { get; set; } = HttpStatusCode.OK;
    public int MemberLookups { get; private set; }
    public string? LastMemberLookupToken { get; private set; }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (path.EndsWith("/oauth2/token", StringComparison.Ordinal))
        {
            return Json($$"""{"access_token":"{{AccessToken}}","token_type":"Bearer","expires_in":604800,"scope":"identify guilds.members.read"}""");
        }

        if (path.EndsWith("/users/@me", StringComparison.Ordinal))
        {
            var name = LoginUserId == UserId ? "Ada Lovelace" : $"Player {LoginUserId}";
            return Json($$"""{"id":"{{LoginUserId}}","username":"ada","global_name":"{{name}}","avatar":"abc123","discriminator":"0"}""");
        }

        if (path.Contains("/guilds/", StringComparison.Ordinal) && path.EndsWith("/member", StringComparison.Ordinal))
        {
            MemberLookups++;
            LastMemberLookupToken = request.Headers.Authorization?.Parameter;
            return Task.FromResult(new HttpResponseMessage(MemberStatus) { Content = new StringContent("{}") });
        }

        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    private static Task<HttpResponseMessage> Json(string body) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    });
}

/// <summary>An in-memory casino table: the web casino's tests do not need PostgreSQL.</summary>
public sealed class FakeCasinoDatabase : ICasinoDatabase
{
    public FakeCasinoRepo Repo { get; } = new();

    public ICasinoRepo? CasinoQuery => Repo;
}

public sealed class FakeCasinoRepo : ICasinoRepo
{
    public Dictionary<string, CasinoUser> Users { get; } = [];
    public List<TokenTransaction> Transactions { get; } = [];

    /// <summary>Makes every balance change fail, as when the database drops.</summary>
    public bool FailAdjust { get; set; }

    public Task<CasinoUser> InsertCasinoUser(CasinoUser user)
    {
        Users[user.UserID] = user;
        return Task.FromResult(user);
    }

    /// <summary>Makes every account read fail once a transfer has moved tokens, as when the database drops just after it.</summary>
    public bool FailReadsAfterTransfer { get; set; }

    private bool _transferred;

    public Task<CasinoUser> GetCasinoUser(string userId) =>
        FailReadsAfterTransfer && _transferred
            ? throw new InvalidOperationException("The database is down.")
            : Task.FromResult(Users.GetValueOrDefault(userId)!);

    public Task<TokenTransaction> InsertTransaction(TokenTransaction tokenTransaction)
    {
        lock (Transactions)
        {
            // Like the table's serial column: every row gets the next ID.
            tokenTransaction.Id = Transactions.Count == 0 ? 1 : Transactions.Max(t => t.Id) + 1;
            Transactions.Add(tokenTransaction);
        }
        return Task.FromResult(tokenTransaction);
    }

    /// <summary>Like the SQL statement: richest first, equal balances by account ID. Copies, as rows read from a table are: a later balance change must not reach a list already read.</summary>
    public Task<IList<CasinoUser>> GetTopTokenHolders(int limit) =>
        Task.FromResult<IList<CasinoUser>>([.. Users.Values.OrderByDescending(u => u.Tokens).ThenBy(u => u.UserID, StringComparer.Ordinal).Take(limit)
            .Select(u => new CasinoUser { UserID = u.UserID, Tokens = u.Tokens, DisplayName = u.DisplayName })]);

    public Task UpdateTokens(string userId, long tokens, DateTime updatedAt) => throw new NotSupportedException();
    /// <summary>Like the SQL statement: the balance never goes below 0, and a missing user changes nothing.</summary>
    public Task<long?> AdjustTokens(string userId, long delta, DateTime updatedAt)
    {
        if (FailAdjust)
            throw new InvalidOperationException("The database is down.");
        if (!Users.TryGetValue(userId, out var user))
            return Task.FromResult<long?>(null);
        user.Tokens = Math.Max(0, user.Tokens + delta);
        return Task.FromResult<long?>(user.Tokens);
    }

    public Task<long?> TryDebitTokens(string userId, long amount, DateTime updatedAt)
    {
        if (!Users.TryGetValue(userId, out var user) || user.Tokens < amount)
            return Task.FromResult<long?>(null);
        user.Tokens -= amount;
        return Task.FromResult<long?>(user.Tokens);
    }

    /// <summary>Like the SQL statement: moves the amount only when both accounts exist and the sender's balance covers it.</summary>
    public Task<long?> TransferTokens(string fromUserId, string toUserId, long amount, DateTime updatedAt)
    {
        if (!Users.TryGetValue(fromUserId, out var from) || !Users.TryGetValue(toUserId, out var to) || from.Tokens < amount)
            return Task.FromResult<long?>(null);
        from.Tokens -= amount;
        to.Tokens += amount;
        _transferred = true;
        return Task.FromResult<long?>(to.Tokens);
    }

    /// <summary>Like the SQL statement: pays and stamps the claim only when the last one is at or before <paramref name="eligibleBefore"/>.</summary>
    public Task<long?> ClaimDailyReward(string userId, long reward, DateTime now, DateTime eligibleBefore)
    {
        if (!Users.TryGetValue(userId, out var user) || user.LastDailyReward > eligibleBefore)
            return Task.FromResult<long?>(null);
        user.Tokens += reward;
        user.LastDailyReward = now;
        return Task.FromResult<long?>(user.Tokens);
    }
    public Task<IList<CasinoUser>> GetCasinoUserNames() => throw new NotSupportedException();
    public Task SetDisplayName(string userId, string? displayName)
    {
        if (Users.TryGetValue(userId, out var user))
            user.DisplayName = displayName;
        return Task.FromResult(0);
    }

    /// <summary>Makes every name read fail, as when the bot has not added the name column yet.</summary>
    public Exception? NameReadFailure { get; set; }

    public Task<IList<CasinoUser>> GetNamedCasinoUsers(string[] userIds)
    {
        if (NameReadFailure is { } failure)
            throw failure;
        return Task.FromResult<IList<CasinoUser>>([.. Users.Values.Where(u => u.DisplayName is not null && userIds.Contains(u.UserID)).Select(NameOnly)]);
    }

    /// <summary>Like the SQL statement: a literal, case-insensitive contains over named accounts, names starting with the text first, then alphabetical.</summary>
    public Task<IList<CasinoUser>> SearchCasinoUsersByName(string text, string exceptUserId, int limit)
    {
        if (NameReadFailure is { } failure)
            throw failure;
        var found = Users.Values
            .Where(u => u.DisplayName is not null && u.UserID != exceptUserId && u.DisplayName.Contains(text, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(u => u.DisplayName!.StartsWith(text, StringComparison.OrdinalIgnoreCase))
            .ThenBy(u => u.DisplayName!.ToLowerInvariant(), StringComparer.Ordinal)
            .ThenBy(u => u.UserID, StringComparer.Ordinal)
            .Take(limit)
            .Select(NameOnly);
        return Task.FromResult<IList<CasinoUser>>([.. found]);
    }

    private static CasinoUser NameOnly(CasinoUser user) => new() { UserID = user.UserID, DisplayName = user.DisplayName };
    public Task DeleteCasinoUser(string userId) => throw new NotSupportedException();
    public Task ClearAllCasinoUsers() => throw new NotSupportedException();
    public Task<IList<TokenTransaction>> GetUserTransactionHistory(string userId, int limit) => throw new NotSupportedException();

    public Task<IList<TokenTransaction>> GetUserTransactionsBefore(string userId, int beforeId, int limit)
    {
        lock (Transactions)
        {
            return Task.FromResult<IList<TokenTransaction>>([.. Transactions.Where(t => t.UserID == userId && t.Id < beforeId).OrderByDescending(t => t.Id).Take(limit)]);
        }
    }
    public Task<IList<TokenTransaction>> GetRecentTransactions(int limit) => throw new NotSupportedException();
    public Task ClearAllTransactions() => throw new NotSupportedException();

    /// <summary>Makes the transaction reads of a whole kind fail, as when the database drops.</summary>
    public bool FailTransactionReads { get; set; }

    /// <summary>Counts the reads of a whole kind, to see how often a ranking reaches the database.</summary>
    public int TransactionsOfTypeReads { get; private set; }

    public Task<IList<TokenTransaction>> GetTransactionsOfType(string transactionType)
    {
        TransactionsOfTypeReads++;
        if (FailTransactionReads)
            throw new InvalidOperationException("The database is down.");
        lock (Transactions)
        {
            return Task.FromResult<IList<TokenTransaction>>([.. OfType(transactionType).OrderByDescending(t => t.CreatedAt)]);
        }
    }

    public Task<IList<TokenTransaction>> GetUserTransactionsOfType(string userId, string transactionType)
    {
        if (FailTransactionReads)
            throw new InvalidOperationException("The database is down.");
        lock (Transactions)
        {
            return Task.FromResult<IList<TokenTransaction>>([.. OfType(transactionType).Where(t => t.UserID == userId).OrderByDescending(t => t.CreatedAt)]);
        }
    }

    private IEnumerable<TokenTransaction> OfType(string transactionType) => Transactions.Where(t => t.TransactionType == transactionType);
    /// <summary>The jackpot in hundredths of a token, kept like the SQL statements keep it.</summary>
    public long Pot { get; set; } = SlotSettlementMath.JackpotFloorHundredths;

    public Task<CasinoJackpot?> GetJackpot() => Task.FromResult<CasinoJackpot?>(new CasinoJackpot { Id = 1, Amount = Pot });
    public Task<long> AddJackpotContribution(long contributionHundredths, DateTime updatedAt) => Task.FromResult(Pot += contributionHundredths);

    public Task<long> ClaimJackpotShare(int bet, long floorHundredths, DateTime updatedAt)
    {
        var share = SlotSettlementMath.JackpotShare(Pot, bet);
        Pot = SlotSettlementMath.PotAfterClaim(Pot, share);
        return Task.FromResult(share);
    }

    public Task<long> TestCasinoConnection() => throw new NotSupportedException();
}

/// <summary>The slots' balance, jackpot and transactions in memory, so a hub test sees exactly what a spin settled.</summary>
public sealed class FakeSlotsLedger : ISlotsLedger
{
    public long Tokens { get; set; } = 1_000;
    public long Pot { get; set; } = SlotSettlementMath.JackpotFloorHundredths;

    /// <summary>One entry per settlement: the recorded net amount and the transaction details.</summary>
    public List<(long Net, Dictionary<string, string> Details)> Settlements { get; } = [];

    public Task<long> GetTokens(string userId) => Task.FromResult(Tokens);

    public Task<bool> Reserve(string userId, long bet)
    {
        if (Tokens < bet)
            return Task.FromResult(false);
        Tokens -= bet;
        return Task.FromResult(true);
    }

    public Task Release(string userId, long bet)
    {
        Tokens += bet;
        return Task.CompletedTask;
    }

    public Task<long> Settle(string userId, long payout, long net, Dictionary<string, string> details)
    {
        Tokens += payout;
        Settlements.Add((net, details));
        return Task.FromResult(Tokens);
    }

    public Task<long> GetPot() => Task.FromResult(Pot);

    public Task<long> AddContribution(long hundredths) => Task.FromResult(Pot += hundredths);

    public Task<long> ClaimShare(int bet)
    {
        var share = SlotSettlementMath.JackpotShare(Pot, bet);
        Pot = SlotSettlementMath.PotAfterClaim(Pot, share);
        return Task.FromResult(share);
    }
}

/// <summary>Hands out the scripted values in order, so a test chooses the reel stops and the hold roll.</summary>
public sealed class ScriptedSlotRandom : ISlotRandom
{
    private readonly Queue<int> _values = new();

    public void Enqueue(params int[] values)
    {
        foreach (var value in values)
            _values.Enqueue(value);
    }

    public int Next(int maxExclusive)
    {
        var value = _values.Dequeue();
        Assert.InRange(value, 0, maxExclusive - 1);
        return value;
    }
}

/// <summary>A blackjack dealt from a fixed order of cards: player, dealer, player, dealer, then the draws in order.</summary>
public sealed class RiggedBlackjack(params Card[] order) : Blackjack(order)
{
    /// <summary>Spades of the given values: 1 is an ace, 11–13 are faces.</summary>
    public static Card[] Cards(params int[] values) => values.Select(v => new Card(v, CardSuit.Spades)).ToArray();
}

/// <summary>Keeps the log lines, so a test can check the audit trail.</summary>
public sealed class RecordingLoggingService : ILoggingService
{
    public List<(ExtendedLogSeverity Severity, string Message)> Lines { get; } = [];

    public void LogXp(string channel, string user, float baseXp, float bonusXp, float xpReduce, int totalXp) { }

    public Task Log(LogBehaviour behaviour, string message, ExtendedLogSeverity severity = ExtendedLogSeverity.Info, Embed? embed = null)
    {
        lock (Lines)
            Lines.Add((severity, message));
        return Task.CompletedTask;
    }

    public Task<IUserMessage?> LogComponentsToChannel(MessageComponent components, IReadOnlyCollection<FileAttachment>? files = null, LogTopic topic = LogTopic.General) => Task.FromResult<IUserMessage?>(null);
}
