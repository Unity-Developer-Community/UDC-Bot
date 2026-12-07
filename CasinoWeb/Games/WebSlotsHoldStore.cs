using CasinoWeb.Data;
using DiscordBot.Domain;
using DiscordBot.Services.Fun.Casino;

namespace CasinoWeb.Games;

/// <summary>
/// The web casino's <see cref="ISlotsHoldStore"/>: each player's offer is a saved game of its own (<c>slots-offer:user</c>),
/// protected like the others, so a restart gives the offer back with its held reels and its expiry. An offer holds no tokens:
/// the spin that made it is already paid.
/// </summary>
public sealed class WebSlotsHoldStore(GameSaves saves, TimeProvider time) : ISlotsHoldStore
{
    public Task SaveAsync(ulong userId, SlotsHoldOffer offer) => saves.SaveAsync(GameKeys.SlotsOffer(userId), offer, time.GetUtcNow());

    public Task DeleteAsync(ulong userId) => saves.DeleteAsync(GameKeys.SlotsOffer(userId));

    /// <summary>
    /// Reads a saved offer and checks it can be served: a loss that offered a hold, three reels, a bet the machine takes.
    /// Throws <see cref="SavedGameException"/> otherwise, so the offer is dropped on its own.
    /// </summary>
    public static SlotsHoldOffer Check(SlotsHoldOffer offer)
    {
        var result = offer.Result;
        var valid = result is { HoldOffered: true, IsRespin: false }
            && result.Stops.Count == SlotMachine.ReelCount
            && result.Symbols.Count == SlotMachine.ReelCount
            && offer.Held.Count == SlotMachine.ReelCount
            && offer.Bet is >= SlotMachine.MinBet and <= SlotMachine.MaxBet
            && Enumerable.Range(0, SlotMachine.ReelCount).All(reel =>
                result.Stops[reel] >= 0 && result.Stops[reel] < SlotMachine.Reels[reel].Count && SlotMachine.Reels[reel][result.Stops[reel]] == result.Symbols[reel]);
        if (!valid)
        {
            throw new SavedGameException($"The saved hold offer {offer.OfferId} is not a valid offer");
        }

        return offer;
    }
}
