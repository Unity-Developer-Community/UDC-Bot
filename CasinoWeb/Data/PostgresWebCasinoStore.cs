using DiscordBot.Domain;
using DiscordBot.Extensions;
using Insight.Database;
using Insight.Database.Providers.PostgreSQL;
using Npgsql;

namespace CasinoWeb.Data;

/// <summary>
/// <see cref="IWebCasinoStore"/> over the bot's PostgreSQL. Each money move is one database transaction; the balance and the
/// history row go through <see cref="ICasinoRepo"/> bound to that transaction, so their SQL stays the one the bot runs
/// (<c>docs/decisions.md</c> D4: the balance only ever changes through the repository's single relative statements).
/// Every move locks the bet's row first and the balance row second, so two moves never wait on each other in a circle.
/// </summary>
public sealed class PostgresWebCasinoStore : IWebCasinoStore
{
    public const string StakesTable = "casino_web_stakes";
    public const string GamesTable = "casino_web_games";

    private readonly string _connectionString;

    public PostgresWebCasinoStore(string connectionString)
    {
        PostgreSQLInsightDbProvider.RegisterProvider();
        _connectionString = connectionString;
    }

    public async Task EnsureTablesAsync(CancellationToken cancellationToken = default)
    {
        // Unquoted identifiers and signed types: docs/decisions.md D2.
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.ExecuteSqlAsync($"""
            CREATE TABLE IF NOT EXISTS {StakesTable} (
                Game text NOT NULL,
                UserId text NOT NULL,
                Amount bigint NOT NULL,
                UpdatedAt timestamptz NOT NULL,
                PRIMARY KEY (Game, UserId));
            CREATE TABLE IF NOT EXISTS {GamesTable} (
                Game text PRIMARY KEY,
                State bytea NOT NULL,
                UpdatedAt timestamptz NOT NULL);
            """);
    }

    public async Task<bool> TryDebitAsync(string userId, string game, long amount)
    {
        var now = DateTime.UtcNow;
        await using var transaction = await OpenAsync();
        await transaction.ExecuteSqlAsync($"""
            INSERT INTO {StakesTable} (Game, UserId, Amount, UpdatedAt) VALUES (@game, @userId, @amount, @now)
            ON CONFLICT (Game, UserId) DO UPDATE SET Amount = {StakesTable}.Amount + EXCLUDED.Amount, UpdatedAt = EXCLUDED.UpdatedAt
            """, new { game, userId, amount, now });

        // A refused debit leaves the transaction uncommitted: disposing it rolls the bet back too.
        if (await transaction.As<ICasinoRepo>().TryDebitTokens(userId, amount, now) is null)
            return false;

        transaction.Commit();
        return true;
    }

    public async Task<Settlement?> SettleAsync(string userId, string game, long staked, long credited, long recordedAmount, Dictionary<string, string> details)
    {
        await using var transaction = await OpenAsync();
        if (await DeleteStakeAsync(transaction, userId, game) is not { } held)
            return null;

        // Above what this game took: left by an earlier game with the same key, given back rather than lost with this bet.
        var leftInPlay = Math.Max(0, held - staked);
        var balance = await PayAsync(transaction, userId, credited + leftInPlay, recordedAmount, details);
        transaction.Commit();
        return new Settlement(balance, leftInPlay);
    }

    public async Task<long> CreditAsync(string userId, long credited, long recordedAmount, Dictionary<string, string> details)
    {
        await using var transaction = await OpenAsync();
        var balance = await PayAsync(transaction, userId, credited, recordedAmount, details);
        transaction.Commit();
        return balance;
    }

    public async Task<long> GiveBackAsync(string userId, string game, long? amount = null)
    {
        await using var transaction = await OpenAsync();
        if (await LowerStakeAsync(transaction, userId, game, amount) is not { } given)
            return 0;

        if (given > 0 && await transaction.As<ICasinoRepo>().AdjustTokens(userId, given, DateTime.UtcNow) is null)
            throw new InvalidOperationException($"Casino user {userId} has no balance row");

        transaction.Commit();
        return given;
    }

    public async Task<long> DiscardAsync(string userId, string game, long amount)
    {
        await using var transaction = await OpenAsync();
        var discarded = await LowerStakeAsync(transaction, userId, game, amount) ?? 0;
        transaction.Commit();
        return discarded;
    }

    public async Task<IReadOnlyList<Stake>> GetStakesAsync()
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        return (await connection.QuerySqlAsync<Stake>($"SELECT Game, UserId, Amount FROM {StakesTable} ORDER BY Game, UserId")).ToList();
    }

    public async Task SaveGameAsync(string game, byte[] state, DateTimeOffset updatedAt)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.ExecuteSqlAsync($"""
            INSERT INTO {GamesTable} (Game, State, UpdatedAt) VALUES (@game, @state, @updatedAt)
            ON CONFLICT (Game) DO UPDATE SET State = EXCLUDED.State, UpdatedAt = EXCLUDED.UpdatedAt
            """, new { game, state, updatedAt = updatedAt.UtcDateTime });
    }

    public async Task DeleteGameAsync(string game)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.ExecuteSqlAsync($"DELETE FROM {GamesTable} WHERE Game = @game", new { game });
    }

    public async Task<IReadOnlyList<SavedGame>> GetGamesAsync()
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        var rows = await connection.QuerySqlAsync<GameRow>($"SELECT Game, State, UpdatedAt FROM {GamesTable} ORDER BY Game");
        return [.. rows.Select(r => new SavedGame(r.Game, r.State, new DateTimeOffset(DateTime.SpecifyKind(r.UpdatedAt, DateTimeKind.Utc))))];
    }

    public async Task DeleteAllGamesAsync()
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.ExecuteSqlAsync($"DELETE FROM {GamesTable}");
    }

    private sealed record GameRow(string Game, byte[] State, DateTime UpdatedAt);

    private async Task<DbConnectionWrapper> OpenAsync()
    {
        var connection = new NpgsqlConnection(_connectionString);
        try
        {
            return await connection.OpenWithTransactionAsync();
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    /// <summary>Lowers the bet in play by <paramref name="amount"/> (all of it when <c>null</c>), never below 0.</summary>
    /// <returns>What was taken off the bet; <c>null</c> when there is no bet.</returns>
    private static async Task<long?> LowerStakeAsync(DbConnectionWrapper transaction, string userId, string game, long? amount)
    {
        var held = await transaction.ExecuteScalarSqlAsync<long?>(
            $"SELECT Amount FROM {StakesTable} WHERE Game = @game AND UserId = @userId FOR UPDATE", new { game, userId });
        if (held is not { } holding)
            return null;

        var lowered = amount is { } requested ? Math.Clamp(requested, 0, holding) : holding;
        if (lowered >= holding)
        {
            await DeleteStakeAsync(transaction, userId, game);
        }
        else if (lowered > 0)
        {
            await transaction.ExecuteSqlAsync(
                $"UPDATE {StakesTable} SET Amount = Amount - @lowered, UpdatedAt = @now WHERE Game = @game AND UserId = @userId",
                new { game, userId, lowered, now = DateTime.UtcNow });
        }

        return lowered;
    }
    private static Task<long?> DeleteStakeAsync(DbConnectionWrapper transaction, string userId, string game) =>
        transaction.ExecuteScalarSqlAsync<long?>(
            $"DELETE FROM {StakesTable} WHERE Game = @game AND UserId = @userId RETURNING Amount", new { game, userId });

    /// <summary>The credit and the history row <c>CasinoService.UpdateUserTokens</c> writes: the balance never goes below 0.</summary>
    private static async Task<long> PayAsync(DbConnectionWrapper transaction, string userId, long credited, long recordedAmount, Dictionary<string, string> details)
    {
        var repo = transaction.As<ICasinoRepo>();
        var balance = await repo.AdjustTokens(userId, credited, DateTime.UtcNow)
            ?? throw new InvalidOperationException($"Casino user {userId} has no balance row");
        await repo.InsertTransaction(TokenTransaction.Create(userId, recordedAmount, TransactionKind.Game, details));
        return balance;
    }
}
