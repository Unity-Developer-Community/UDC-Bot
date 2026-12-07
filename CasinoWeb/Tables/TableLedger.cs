using CasinoWeb.Data;
using DiscordBot.Services.Fun.Casino;
using DiscordBot.Services.Logging;

namespace CasinoWeb.Tables;

public enum TakeResult
{
    Taken,
    Insufficient,
    Failed,
}

/// <summary>
/// The tokens of the tables. Every blind and bet is taken from the balance when it is made, so a hand can never be played with
/// money spent elsewhere, and recorded as the player's bet in play for that hand (<c>poker:table:hand</c>) in the same
/// database transaction. The hand then pays the winnings and deletes the bet, or the table gives back what a hand never
/// finished; a payout or give-back pays nothing when the bet is already gone. Each step is logged with the user, the table,
/// the hand and the amount (prefix <c>WebPoker</c>).
/// </summary>
public sealed class TableLedger(CasinoService casino, IWebCasinoStore store, ILoggingService logging)
{
    private const string Log = "WebPoker";

    public async Task<long> GetBalanceAsync(ulong userId) => (await casino.GetOrCreateCasinoUser(userId.ToString())).Tokens;

    public async Task<TakeResult> TryTakeAsync(ulong userId, long amount, int tableId, int handNumber)
    {
        var where = Where(tableId, handNumber);
        try
        {
            await casino.GetOrCreateCasinoUser(userId.ToString());
            if (!await store.TryDebitAsync(userId.ToString(), StakeKeys.Poker(tableId, handNumber), amount))
            {
                return TakeResult.Insufficient;
            }
        }
        catch (Exception ex)
        {
            await logging.LogChannelAndFile($"{Log}: ERROR taking {amount} tokens from user {userId}, {where}: {ex.Message}", ExtendedLogSeverity.Error);
            return TakeResult.Failed;
        }

        await logging.LogChannelAndFile($"{Log}: took {amount} tokens from user {userId}, {where}");
        return TakeResult.Taken;
    }

    /// <summary>Best effort: a failure is logged with the amount instead of thrown.</summary>
    public async Task GiveBackAsync(ulong userId, long amount, int tableId, int handNumber)
    {
        var where = Where(tableId, handNumber);
        try
        {
            var given = await store.GiveBackAsync(userId.ToString(), StakeKeys.Poker(tableId, handNumber), amount);
            if (given == 0)
            {
                await logging.LogChannelAndFile($"{Log}: no bet in play to give back {amount} tokens to user {userId}, {where}", ExtendedLogSeverity.Warning);
                return;
            }

            await logging.LogChannelAndFile($"{Log}: gave back {given} tokens to user {userId}, {where}");
        }
        catch (Exception ex)
        {
            await logging.LogChannelAndFile(
                $"{Log}: could not give back {amount} tokens to user {userId}, {where}: {ex.Message}. The bet stays in play and is given back at the next start.",
                ExtendedLogSeverity.Error);
        }
    }

    /// <summary>Credits the winnings and records the hand's net result as one <c>Game</c> transaction, in the transaction that deletes the bet.</summary>
    /// <param name="staked">What the player put in, already taken from the balance.</param>
    public async Task<bool> SettleAsync(ulong userId, long credited, long staked, string gameName, int tableId, int handNumber)
    {
        var where = Where(tableId, handNumber);
        var net = credited - staked;
        Settlement? settlement;
        try
        {
            settlement = await store.SettleAsync(userId.ToString(), StakeKeys.Poker(tableId, handNumber), staked, credited, net, new Dictionary<string, string> { ["game"] = gameName });
        }
        catch (Exception ex)
        {
            await logging.LogChannelAndFile(
                $"{Log}: could not settle {where} of user {userId}: owed {credited} tokens (staked {staked}, result {net}), already taken from the balance. " +
                $"The bet stays in play and is given back at the next start; check the balance, then credit the winnings above it with /admin casino tokens-add if needed. {ex.Message}",
                ExtendedLogSeverity.Error);
            return false;
        }

        if (settlement is null)
        {
            await logging.LogChannelAndFile(
                $"{Log}: no bet in play to settle {where} of user {userId}: nothing paid (staked {staked}, credited {credited}, result {net})", ExtendedLogSeverity.Warning);
            return false;
        }

        if (settlement.LeftInPlay > 0)
        {
            await logging.LogChannelAndFile($"{Log}: gave back {settlement.LeftInPlay} tokens left in play from an earlier game to user {userId}, {where}");
        }

        await logging.LogChannelAndFile($"{Log}: settled {where} of user {userId}: staked {staked}, credited {credited}, result {net}");
        return true;
    }

    private static string Where(int tableId, int handNumber) => $"table {tableId}, hand {handNumber}";
}
