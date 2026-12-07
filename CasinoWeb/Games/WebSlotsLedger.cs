using CasinoWeb.Data;
using DiscordBot.Services.Fun.Casino;
using DiscordBot.Services.Logging;

namespace CasinoWeb.Games;

/// <summary>
/// The web casino's <see cref="ISlotsLedger"/>: the jackpot and the balance reads stay the bot's <see cref="CasinoSlotsLedger"/>,
/// which it wraps, and every bet goes through the <see cref="IWebCasinoStore"/>, so it is recorded as the player's bet in play
/// (<c>slots:user</c>) in the transaction that takes it and is paid or given back with it.
/// </summary>
public sealed class WebSlotsLedger(CasinoSlotsLedger inner, CasinoService casino, IWebCasinoStore store, ILoggingService logging) : ISlotsLedger
{
    private const string Log = "WebSlots";

    public Task<long> GetTokens(string userId) => inner.GetTokens(userId);

    public async Task<bool> Reserve(string userId, long bet)
    {
        await casino.GetOrCreateCasinoUser(userId);
        return await store.TryDebitAsync(userId, StakeKeys.Slots(userId), bet);
    }

    public Task Release(string userId, long bet) => store.GiveBackAsync(userId, StakeKeys.Slots(userId), bet);

    public async Task<long> Settle(string userId, long payout, long net, Dictionary<string, string> details)
    {
        // A free respin has no bet in play: its win is only credited.
        if (details.ContainsKey(SlotsService.RespinDetail))
            return await store.CreditAsync(userId, payout, net, details);

        // The bet is what the payout exceeds by the net result.
        var staked = payout - net;
        Settlement? settlement;
        try
        {
            settlement = await store.SettleAsync(userId, StakeKeys.Slots(userId), staked, payout, net, details);
        }
        catch when (payout > 0)
        {
            // SlotsService reports a failed win as "the bet was already taken, credit the payout": make that true, so the next
            // start does not give the bet back as well. A losing spin is different: SlotsService gives its bet back itself.
            await TakeBetOutOfPlayAsync(userId, staked, payout);
            throw;
        }

        if (settlement is null)
        {
            // SlotsService logs a failed win as "credit the payout" right after; the bet already came back, so that amount is too high.
            if (payout > 0)
            {
                await logging.LogChannelAndFile(
                    $"{Log}: user {userId} has no slots bet in play for a win of {payout} tokens: nothing was paid and the bet was already given back, " +
                    $"so credit only {Math.Max(0, payout - staked)} tokens (the payout minus the bet) with /admin casino tokens-add, not the amount of the next line.",
                    ExtendedLogSeverity.Error);
            }

            throw new InvalidOperationException($"User {userId} has no slots bet in play: nothing was paid.");
        }

        if (settlement.LeftInPlay > 0)
            await logging.LogChannelAndFile($"{Log}: gave back {settlement.LeftInPlay} tokens left in play from an earlier game to user {userId}, game {StakeKeys.Slots(userId)}");

        return settlement.Balance;
    }

    public Task<long> GetPot() => inner.GetPot();

    public Task<long> AddContribution(long hundredths) => inner.AddContribution(hundredths);

    public Task<long> ClaimShare(int bet) => inner.ClaimShare(bet);

    // Best effort, no payment: the bet stays taken.
    private async Task TakeBetOutOfPlayAsync(string userId, long bet, long payout)
    {
        try
        {
            await store.DiscardAsync(userId, StakeKeys.Slots(userId), bet);
        }
        catch (Exception ex)
        {
            await logging.LogChannelAndFile(
                $"{Log}: could not take the bet of {bet} tokens of user {userId} out of play after a win of {payout} tokens failed to settle: {ex.Message}. " +
                $"The bet comes back at the next start, so credit only {Math.Max(0, payout - bet)} tokens (the payout minus the bet) with /admin casino tokens-add, not the amount of the next line.",
                ExtendedLogSeverity.Error);
        }
    }
}
