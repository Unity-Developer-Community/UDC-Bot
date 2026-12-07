using DiscordBot.Services.Logging;

namespace CasinoWeb.Data;

/// <summary>
/// Runs before the server takes requests: creates the casino's own tables, gives back every bet a previous run left in play
/// and deletes every saved game. No game is restored yet, so a bet in play at start belongs to a game that no longer exists.
/// Each give-back is logged with the user, the game and the amount. A database that cannot be read stops the start.
/// </summary>
public sealed class StartupRecovery(IWebCasinoStore store, ILoggingService logging) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await store.EnsureTablesAsync(cancellationToken);

        foreach (var stake in await store.GetStakesAsync())
        {
            try
            {
                var given = await store.GiveBackAsync(stake.UserId, stake.Game);
                await logging.LogChannelAndFile($"CasinoStart: gave back {given} tokens to user {stake.UserId}, game {stake.Game}, left in play by a stop or a crash");
            }
            catch (Exception ex)
            {
                // The bet stays in play, and the next start tries again.
                await logging.LogChannelAndFile(
                    $"CasinoStart: ERROR giving back {stake.Amount} tokens to user {stake.UserId}, game {stake.Game}: {ex.Message}. It stays in play until the next start.",
                    ExtendedLogSeverity.Error);
            }
        }

        await store.DeleteAllGamesAsync();
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
