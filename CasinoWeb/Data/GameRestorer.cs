using CasinoWeb.Games;
using CasinoWeb.Tables;
using DiscordBot.Services.Fun.Casino;
using DiscordBot.Services.Logging;

namespace CasinoWeb.Data;

/// <summary>
/// Runs before the server takes requests, so a restart (a deploy or a crash) loses no game. It creates the casino's own tables,
/// puts every saved table (poker, blackjack or Rock Paper Scissors) back through <see cref="TableService.RestoreAsync"/>, which reconciles each running hand with
/// the bets in play, every saved blackjack hand through <see cref="WebBlackjackService.RestoreAsync"/> and every unexpired slots
/// hold offer into <see cref="SlotsService"/>, then gives back every bet in play that no restored game holds (a stop or a crash
/// left it, or its game could not be restored), logging each with the user, the game and the amount, and deletes the saved games
/// it did not restore. A game that cannot be read or replayed is dropped on its own, so one bad save cannot stop the casino from
/// starting; a database that cannot be read stops the start.
/// </summary>
public sealed class GameRestorer(
    IWebCasinoStore store, GameSaves saves, TableService tables, WebBlackjackService blackjack, SlotsService slots, TimeProvider time, ILoggingService logging) : IHostedService
{
    private const string Log = "CasinoStart";

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await store.EnsureTablesAsync(cancellationToken);
        var games = await store.GetGamesAsync();
        var betsInPlay = await store.GetStakesAsync();

        var restored = new HashSet<string>();
        var held = new HashSet<(string Game, string UserId)>();
        foreach (var game in games.OrderBy(g => g.Game, StringComparer.Ordinal))
        {
            if (GameKeys.TryParseBlackjack(game.Game, out var handId))
            {
                await RestoreBlackjackAsync(game, handId, betsInPlay, restored, held);
                continue;
            }

            if (GameKeys.TryParseSlotsOffer(game.Game, out var offerUser))
            {
                await RestoreOfferAsync(game, offerUser, restored);
                continue;
            }

            if (!GameKeys.TryParseTable(game.Game, out var kind, out var tableId))
            {
                await logging.LogChannelAndFile($"{Log}: dropped the saved game {game.Game}, which this casino does not restore", ExtendedLogSeverity.Warning);
                continue;
            }

            // Whatever becomes of the table, its id is not given to a new one: a bet of its hands may still be in play under it.
            tables.ReserveId(tableId);
            try
            {
                var snapshot = saves.Read<TableSnapshot>(game.State);
                if (snapshot.Id != tableId || snapshot.Kind != kind)
                {
                    throw new InvalidOperationException($"The saved game {game.Game} holds {snapshot.Kind} table {snapshot.Id}");
                }

                var (open, bets) = await tables.RestoreAsync(snapshot, game.UpdatedAt, betsInPlay);
                held.UnionWith(bets);
                if (open)
                {
                    restored.Add(game.Game);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await logging.LogChannelAndFile(
                    $"{Log}: ERROR dropped the saved game {game.Game}, it cannot be restored: {ex.Message}. Its bets in play are given back.", ExtendedLogSeverity.Error);
            }
        }

        foreach (var stake in await store.GetStakesAsync())
        {
            if (held.Contains((stake.Game, stake.UserId)))
            {
                continue;
            }

            try
            {
                var given = await store.GiveBackAsync(stake.UserId, stake.Game);
                await logging.LogChannelAndFile($"{Log}: gave back {given} tokens to user {stake.UserId}, game {stake.Game}, left in play by a stop or a crash");
            }
            catch (Exception ex)
            {
                // The bet stays in play, and the next start tries again.
                await logging.LogChannelAndFile(
                    $"{Log}: ERROR giving back {stake.Amount} tokens to user {stake.UserId}, game {stake.Game}: {ex.Message}. It stays in play until the next start.",
                    ExtendedLogSeverity.Error);
            }
        }

        foreach (var game in games.Where(g => !restored.Contains(g.Game)))
        {
            try
            {
                await store.DeleteGameAsync(game.Game);
            }
            catch (Exception ex)
            {
                await logging.LogChannelAndFile($"{Log}: ERROR deleting the saved game {game.Game}: {ex.Message}. The next start drops it again.", ExtendedLogSeverity.Error);
            }
        }
    }

    // Last to stop, so the sweepers are gone: the slots refuse new spins and finish the ones under way. Nothing is given back.
    public Task StopAsync(CancellationToken cancellationToken) => slots.StopAsync(cancellationToken);

    private async Task RestoreBlackjackAsync(SavedGame game, Guid handId, IReadOnlyList<Stake> betsInPlay, HashSet<string> restored, HashSet<(string Game, string UserId)> held)
    {
        try
        {
            var save = saves.Read<BlackjackSave>(game.State);
            if (save.HandId != handId)
            {
                throw new InvalidOperationException($"The saved game {game.Game} holds hand {save.HandId}");
            }

            var (open, bets) = await blackjack.RestoreAsync(save, betsInPlay);
            held.UnionWith(bets);
            if (open)
            {
                restored.Add(game.Game);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await logging.LogChannelAndFile(
                $"{Log}: ERROR dropped the saved game {game.Game}, it cannot be restored: {ex.Message}. Its bet in play is given back.", ExtendedLogSeverity.Error);
        }
    }

    private async Task RestoreOfferAsync(SavedGame game, ulong userId, HashSet<string> restored)
    {
        try
        {
            var offer = WebSlotsHoldStore.Check(saves.Read<SlotsHoldOffer>(game.State));
            // Even a lapsed offer's id is not given again: a page may still hold it.
            slots.ReserveOfferId(offer.OfferId);
            if (offer.ExpiresAt <= time.GetUtcNow())
            {
                await logging.LogChannelAndFile($"{Log}: dropped the saved hold offer {offer.OfferId} of user {userId}: it lapsed", ExtendedLogSeverity.Info);
                return;
            }

            slots.RestoreHold(userId, offer);
            restored.Add(game.Game);
            await logging.LogChannelAndFile($"{Log}: restored the hold offer {offer.OfferId} of user {userId}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await logging.LogChannelAndFile($"{Log}: ERROR dropped the saved game {game.Game}, it cannot be restored: {ex.Message}", ExtendedLogSeverity.Error);
        }
    }
}
