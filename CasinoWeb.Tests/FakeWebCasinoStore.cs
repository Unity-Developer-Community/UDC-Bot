using CasinoWeb.Data;
using DiscordBot.Domain;

namespace CasinoWeb.Tests;

/// <summary>
/// <see cref="IWebCasinoStore"/> over a <see cref="FakeCasinoRepo"/>, with the store's rules: a refused debit leaves no bet,
/// a payout or give-back pays nothing when the bet is gone, and a step that fails changes nothing. One gate serializes the
/// operations, so each is atomic as a database transaction is.
/// </summary>
public sealed class FakeWebCasinoStore(FakeCasinoRepo repo) : IWebCasinoStore
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<(string Game, string UserId), long> _stakes = [];

    public bool TablesEnsured { get; private set; }

    /// <summary>The bets in play, as the start-up recovery would find them.</summary>
    public List<Stake> Stakes
    {
        get
        {
            _gate.Wait();
            try
            {
                return [.. _stakes.Select(s => new Stake(s.Key.Game, s.Key.UserId, s.Value))];
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    /// <summary>Puts a bet in play, or adds to it, as a crash or a failed give-back leaves it, without moving any balance.</summary>
    public void Hold(string userId, string game, long amount)
    {
        _gate.Wait();
        try
        {
            _stakes[(game, userId)] = _stakes.GetValueOrDefault((game, userId)) + amount;
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task EnsureTablesAsync(CancellationToken cancellationToken = default)
    {
        TablesEnsured = true;
        return Task.CompletedTask;
    }

    public Task<bool> TryDebitAsync(string userId, string game, long amount) => RunAsync(async () =>
    {
        if (FailDebits)
            throw new InvalidOperationException("The database is down.");
        if (await repo.TryDebitTokens(userId, amount, DateTime.UtcNow) is null)
            return false;
        _stakes[(game, userId)] = _stakes.GetValueOrDefault((game, userId)) + amount;
        return true;
    });

    /// <summary>Users whose settlement throws, as when the database drops during one player's payment.</summary>
    public HashSet<string> FailSettleFor { get; } = [];

    /// <summary>Runs when a settlement is asked for, before it does anything: a test uses it to make the next saves fail, as a crash after the save of a finished hand does.</summary>
    public Action? BeforeSettle { get; set; }

    public Task<Settlement?> SettleAsync(string userId, string game, long staked, long credited, long recordedAmount, Dictionary<string, string> details) => RunAsync<Settlement?>(async () =>
    {
        BeforeSettle?.Invoke();
        if (FailSettleFor.Contains(userId))
            throw new InvalidOperationException("The database is down.");
        if (!_stakes.TryGetValue((game, userId), out var held))
            return null;

        // The balance first: a failing change leaves the bet in play, as the rolled-back transaction does.
        var leftInPlay = Math.Max(0, held - staked);
        var balance = await PayAsync(userId, credited + leftInPlay, recordedAmount, details);
        _stakes.Remove((game, userId));
        return new Settlement(balance, leftInPlay);
    });

    public Task<long> CreditAsync(string userId, long credited, long recordedAmount, Dictionary<string, string> details) =>
        RunAsync(() => PayAsync(userId, credited, recordedAmount, details));

    public Task<long> GiveBackAsync(string userId, string game, long? amount = null) => RunAsync(async () =>
    {
        if (!_stakes.TryGetValue((game, userId), out var held))
            return 0L;

        var given = amount is { } requested ? Math.Clamp(requested, 0, held) : held;
        if (given > 0 && await repo.AdjustTokens(userId, given, DateTime.UtcNow) is null)
            throw new InvalidOperationException($"Casino user {userId} has no balance row");

        Lower(userId, game, held, given);
        return given;
    });

    public Task<long> DiscardAsync(string userId, string game, long amount) => RunAsync(() =>
    {
        if (!_stakes.TryGetValue((game, userId), out var held))
            return Task.FromResult(0L);

        var discarded = Math.Clamp(amount, 0, held);
        Lower(userId, game, held, discarded);
        return Task.FromResult(discarded);
    });

    public Task<IReadOnlyList<Stake>> GetStakesAsync() => Task.FromResult<IReadOnlyList<Stake>>(Stakes);

    /// <summary>The saved games, by key.</summary>
    public Dictionary<string, SavedGame> Games { get; } = [];

    /// <summary>Every <see cref="SaveGameAsync"/> that succeeded, with its bytes and how many bets were in play at that moment (to tell what was paid before it).</summary>
    public List<(string Game, byte[] State, int StakesInPlay)> SaveLog { get; } = [];

    /// <summary>While set, saving a game throws, as an unreachable database does.</summary>
    public bool FailSaves { get; set; }

    /// <summary>While set, deleting a game throws.</summary>
    public bool FailDeletes { get; set; }

    /// <summary>While set, taking tokens for a game throws, as when the database drops between the balance read and the debit.</summary>
    public bool FailDebits { get; set; }

    /// <summary>Every <see cref="SaveGameAsync"/> call, the failed ones included.</summary>
    public int SaveAttempts { get; private set; }

    public Task SaveGameAsync(string game, byte[] state, DateTimeOffset updatedAt) => RunAsync(() =>
    {
        SaveAttempts++;
        if (FailSaves)
            throw new InvalidOperationException("The database is down.");
        Games[game] = new SavedGame(game, state, updatedAt);
        SaveLog.Add((game, state, _stakes.Count));
        return Task.FromResult(true);
    });

    public Task DeleteGameAsync(string game) => RunAsync(() =>
    {
        if (FailDeletes)
            throw new InvalidOperationException("The database is down.");
        return Task.FromResult(Games.Remove(game));
    });

    public Task<IReadOnlyList<SavedGame>> GetGamesAsync() => RunAsync(() => Task.FromResult<IReadOnlyList<SavedGame>>([.. Games.Values]));

    private async Task<long> PayAsync(string userId, long credited, long recordedAmount, Dictionary<string, string> details)
    {
        var balance = await repo.AdjustTokens(userId, credited, DateTime.UtcNow)
            ?? throw new InvalidOperationException($"Casino user {userId} has no balance row");
        await repo.InsertTransaction(TokenTransaction.Create(userId, recordedAmount, TransactionKind.Game, details));
        return balance;
    }

    private void Lower(string userId, string game, long held, long by)
    {
        if (by >= held)
            _stakes.Remove((game, userId));
        else if (by > 0)
            _stakes[(game, userId)] = held - by;
    }

    private async Task<T> RunAsync<T>(Func<Task<T>> operation)
    {
        await _gate.WaitAsync();
        try
        {
            return await operation();
        }
        finally
        {
            _gate.Release();
        }
    }
}
