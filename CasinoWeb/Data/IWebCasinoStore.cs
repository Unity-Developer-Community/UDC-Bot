using CasinoWeb.Tables;

namespace CasinoWeb.Data;

/// <summary>Tokens the casino holds for one player's game: taken from the balance, not yet paid out or given back.</summary>
/// <param name="Game">The game's key, see <see cref="StakeKeys"/>.</param>
public sealed record Stake(string Game, string UserId, long Amount);

/// <summary>The keys of the bets in play. Each names one game of one player, so a money step can be replayed without paying twice.</summary>
public static class StakeKeys
{
    /// <summary>One table's hand: <c>poker:&lt;table&gt;:&lt;hand&gt;</c>, <c>bjtable:…</c> or <c>rps:…</c> by game.</summary>
    public static string Table(TableGameKind kind, int tableId, int handNumber) => $"{TableKinds.KeyPrefix(kind)}:{tableId}:{handNumber}";

    public static string Blackjack(Guid handId) => $"blackjack:{handId}";

    public static string Slots(string userId) => $"slots:{userId}";
}

/// <summary>The keys of the saved games (<c>casino_web_games</c>): one row per game, rewritten as it changes.</summary>
public static class GameKeys
{
    /// <summary>One row per table (<c>poker:&lt;table&gt;</c>, <c>bjtable:…</c> or <c>rps:…</c> by game); the hand inside it is identified by its hand number.</summary>
    public static string Table(TableGameKind kind, int tableId) => $"{TableKinds.KeyPrefix(kind)}:{tableId}";

    /// <summary>The game and table id of a <see cref="Table"/> key; <c>false</c> for any other key.</summary>
    public static bool TryParseTable(string game, out TableGameKind kind, out int tableId)
    {
        foreach (var candidate in Enum.GetValues<TableGameKind>())
        {
            var prefix = $"{TableKinds.KeyPrefix(candidate)}:";
            if (game.StartsWith(prefix, StringComparison.Ordinal)
                && int.TryParse(game.AsSpan(prefix.Length), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out tableId)
                && Table(candidate, tableId) == game)
            {
                kind = candidate;
                return true;
            }
        }

        kind = default;
        tableId = 0;
        return false;
    }

    /// <summary>One row per open blackjack hand, the same key as the hand's bet in play (<see cref="StakeKeys.Blackjack"/>).</summary>
    public static string Blackjack(Guid handId) => $"blackjack:{handId}";

    /// <summary>The hand id of a <see cref="Blackjack"/> key; <c>false</c> for any other key.</summary>
    public static bool TryParseBlackjack(string game, out Guid handId)
    {
        handId = Guid.Empty;
        return game.StartsWith("blackjack:", StringComparison.Ordinal)
            && Guid.TryParseExact(game.AsSpan("blackjack:".Length), "D", out handId)
            && Blackjack(handId) == game;
    }

    /// <summary>One row per player holding a slots hold offer.</summary>
    public static string SlotsOffer(ulong userId) => $"slots-offer:{userId}";

    /// <summary>The player of a <see cref="SlotsOffer"/> key; <c>false</c> for any other key.</summary>
    public static bool TryParseSlotsOffer(string game, out ulong userId)
    {
        userId = 0;
        return game.StartsWith("slots-offer:", StringComparison.Ordinal)
            && ulong.TryParse(game.AsSpan("slots-offer:".Length), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out userId)
            && SlotsOffer(userId) == game;
    }
}

/// <summary>A saved game as the database holds it: <see cref="State"/> is protected, see <c>GameSaves</c>.</summary>
public sealed record SavedGame(string Game, byte[] State, DateTimeOffset UpdatedAt);

/// <summary>
/// The web casino's own money record: every token the casino takes from a balance for a game is also written as a bet in
/// play (<c>casino_web_stakes</c>), in the same database transaction as the balance change. Paying a game out or giving it
/// back deletes its bet in the same transaction and pays nothing when the bet is already gone, so a replayed step never
/// pays twice, and whatever a crash leaves held is found and given back at the next start.
/// </summary>
public interface IWebCasinoStore
{
    /// <summary>Creates the casino's own tables when they are missing. The bot owns every other table.</summary>
    Task EnsureTablesAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Takes <paramref name="amount"/> from the balance when it covers it and adds it to the game's bet in play. A refused debit
    /// leaves no record. The player's balance row must exist.
    /// </summary>
    /// <returns><c>false</c> when the balance is too low.</returns>
    Task<bool> TryDebitAsync(string userId, string game, long amount);

    /// <summary>
    /// Pays out a game: adds <paramref name="credited"/> to the balance, records one <c>Game</c> transaction of
    /// <paramref name="recordedAmount"/> (what <c>CasinoService.UpdateUserTokens</c> records) and deletes the bet in play.
    /// A bet in play above <paramref name="staked"/>, what the game itself took, was left by an earlier game with the same key
    /// (a give-back or settlement that failed): the surplus is given back to the balance in the same transaction, with no
    /// history row, so it is never lost with this game's bet.
    /// </summary>
    /// <returns>The new balance and the surplus given back; <c>null</c> when the bet in play is gone, and nothing is paid then.</returns>
    Task<Settlement?> SettleAsync(string userId, string game, long staked, long credited, long recordedAmount, Dictionary<string, string> details);

    /// <summary>A payout that has no bet in play (a free respin): the credit and its <c>Game</c> transaction, in one transaction.</summary>
    /// <returns>The new balance.</returns>
    Task<long> CreditAsync(string userId, long credited, long recordedAmount, Dictionary<string, string> details);

    /// <summary>
    /// Gives tokens back to the balance without a history row and lowers the bet in play by that much, deleting it when it reaches 0.
    /// Never gives back more than the bet holds.
    /// </summary>
    /// <param name="amount">What to give back; <c>null</c> gives back the whole bet.</param>
    /// <returns>The tokens given back: 0 when the bet in play is gone.</returns>
    Task<long> GiveBackAsync(string userId, string game, long? amount = null);

    /// <summary>
    /// Lowers the bet in play by <paramref name="amount"/> without paying anything, deleting it when it reaches 0: the tokens are
    /// spent, as when a game is lost and its payout is owed separately. Never lowers it below 0.
    /// </summary>
    /// <returns>The tokens discarded: 0 when the bet in play is gone.</returns>
    Task<long> DiscardAsync(string userId, string game, long amount);

    Task<IReadOnlyList<Stake>> GetStakesAsync();

    /// <summary>Writes a game's saved state, replacing the one before it.</summary>
    /// <param name="updatedAt">When the state was saved, by the caller's clock; a restore compares it with the time it runs.</param>
    Task SaveGameAsync(string game, byte[] state, DateTimeOffset updatedAt);

    /// <summary>Deletes a game's saved state; nothing happens when it has none.</summary>
    Task DeleteGameAsync(string game);

    Task<IReadOnlyList<SavedGame>> GetGamesAsync();
}

/// <summary>What a settlement paid.</summary>
/// <param name="Balance">The balance after it.</param>
/// <param name="LeftInPlay">Tokens given back that an earlier game with the same key had left in play, 0 normally.</param>
public sealed record Settlement(long Balance, long LeftInPlay);
