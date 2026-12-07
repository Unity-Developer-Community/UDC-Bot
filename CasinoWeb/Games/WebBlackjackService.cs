using System.Collections.Concurrent;
using CasinoWeb.Data;
using DiscordBot.Domain;
using DiscordBot.Services.Logging;
using DiscordBot.Services.Fun.Casino;
using DiscordBot.Settings;

namespace CasinoWeb.Games;

public enum BlackjackStatus
{
    Ok,
    InvalidBet,
    InsufficientTokens,
    /// <summary>A deal was asked while the player's previous hand is still open; the result carries that hand.</summary>
    HandInProgress,
    /// <summary>The player has no open hand: it was finished or timed out.</summary>
    NoHand,
    /// <summary>The action is not possible in the hand's current state.</summary>
    NotAllowed,
    Failed,
}

/// <summary>What the player may see of a hand. While the player acts, the dealer's second card is not in it.</summary>
/// <param name="Bet">The tokens at stake, doubled by a double down.</param>
/// <param name="DealerCards">The dealer's visible cards: only the first while the hand is open.</param>
/// <param name="DealerValue">The value of <paramref name="DealerCards"/>.</param>
/// <param name="Credited">Tokens given back to the balance at the end: twice the bet for a win, the bet for a tie, 0 for a loss.</param>
/// <param name="Net">The hand's result for the player, <paramref name="Credited"/> minus <paramref name="Bet"/>, recorded as the transaction.</param>
/// <param name="Allowed">The actions the player can take now; empty once finished.</param>
public sealed record BlackjackHandView(
    Guid HandId,
    long Bet,
    IReadOnlyList<Card> PlayerCards,
    int PlayerValue,
    IReadOnlyList<Card> DealerCards,
    int DealerValue,
    bool IsFinished,
    GamePlayerResult Result,
    long Credited,
    long Net,
    IReadOnlyList<BlackjackPlayerAction> Allowed);

/// <summary>The result of a deal or an action. <see cref="Balance"/> is the balance after it, 0 when the call was refused before reading it.</summary>
public sealed record BlackjackPlay(BlackjackStatus Status, BlackjackHandView? Hand = null, long Balance = 0);

/// <summary>
/// Solo blackjack against the dealer for the web casino, one open hand per player. The Discord rules run unchanged
/// (<see cref="Blackjack"/> in a <see cref="GameSession{TGame}"/>); what this adds is money safety: every bet is reserved
/// from the balance before it is played, so a hand can never be lost to a balance spent elsewhere, and a reserved bet is
/// always either settled or given back. Each bet is also recorded as the hand's bet in play (<see cref="IWebCasinoStore"/>),
/// in the same database transaction as the balance change, so a crash that skips both leaves a bet the next start gives
/// back. Each reservation, settlement and release is logged with the user, the hand and the amount.
/// <para>
/// A hand is also saved (<see cref="GameSaves"/>) after the deal and after every action, before the hand is paid, and the save
/// is deleted once it is paid: <see cref="RestoreAsync"/> replays it at the next start, so the hand plays on where it was.
/// </para>
/// </summary>
public sealed class WebBlackjackService(CasinoService casino, IWebCasinoStore store, GameSaves saves, BotSettings settings, ILoggingService logging, TimeProvider time, Func<Blackjack> newGame)
{
    public const long MinBet = 1;
    private const string Log = "WebBlackjack";

    // One seat per player who ever played: bounded by the number of guild members. The gate serializes a player's calls,
    // so two clicks can never act on the same hand at once.
    private readonly ConcurrentDictionary<ulong, Seat> _seats = new();
    private volatile bool _stopped;

    private TimeSpan IdleTimeout => TimeSpan.FromMinutes(settings.Casino.GameTimeoutMinutes);

    /// <summary>The player's open hand, or <c>null</c>, so a page that was closed mid-hand can resume it.</summary>
    public async Task<BlackjackHandView?> GetOpenHandAsync(ulong userId, long balance)
    {
        if (!_seats.TryGetValue(userId, out var seat))
            return null;
        return await seat.RunAsync(() => Task.FromResult(seat.Hand is { } hand ? View(hand, balance) : null));
    }

    public async Task<BlackjackPlay> DealAsync(ulong userId, long bet)
    {
        if (bet < MinBet)
            return new BlackjackPlay(BlackjackStatus.InvalidBet);

        var seat = _seats.GetOrAdd(userId, _ => new Seat());
        return await seat.RunAsync(async () =>
        {
            var id = userId.ToString();
            if (seat.Hand is { } open)
            {
                var balance = (await casino.GetOrCreateCasinoUser(id)).Tokens;
                return new BlackjackPlay(BlackjackStatus.HandInProgress, View(open, balance), balance);
            }

            // Checked inside the gate: a deal that waited on it while the server began stopping must not reserve anything.
            if (_stopped)
                return new BlackjackPlay(BlackjackStatus.Failed);

            var handId = Guid.NewGuid();
            try
            {
                if (!await TryDebitAsync(id, handId, bet))
                    return new BlackjackPlay(BlackjackStatus.InsufficientTokens);
            }
            catch (Exception ex)
            {
                await logging.LogChannelAndFile($"{Log}: ERROR reserving {bet} tokens for user {userId}: {ex}", ExtendedLogSeverity.Error);
                return new BlackjackPlay(BlackjackStatus.Failed);
            }
            await logging.LogChannelAndFile($"{Log}: reserved {bet} tokens for user {userId}, hand {handId}");

            OpenHand hand;
            try
            {
                hand = StartHand(handId, userId, bet, newGame());
            }
            catch (Exception ex)
            {
                await logging.LogChannelAndFile($"{Log}: ERROR dealing hand {handId} for user {userId}: {ex}", ExtendedLogSeverity.Error);
                await ReleaseAsync(userId, handId, bet);
                return new BlackjackPlay(BlackjackStatus.Failed);
            }

            seat.Hand = hand;
            // Saved before a blackjack on the deal is paid: a crash between the two pays it at the next start.
            await SaveAsync(hand);
            // A blackjack on the deal leaves the player nothing to do: the dealer plays and the hand settles at once.
            if (hand.Game.CurrentPlayer is null)
                return await FinishAsync(seat, hand, reason: "blackjack on the deal");

            try
            {
                var after = (await casino.GetOrCreateCasinoUser(id)).Tokens;
                return new BlackjackPlay(BlackjackStatus.Ok, View(hand, after), after);
            }
            catch (Exception ex)
            {
                // The hand is dealt and open: the client asks for the state again and resumes it.
                await logging.LogChannelAndFile($"{Log}: ERROR reading the balance after dealing hand {handId} for user {userId}: {ex}", ExtendedLogSeverity.Error);
                return new BlackjackPlay(BlackjackStatus.Failed);
            }
        });
    }

    public async Task<BlackjackPlay> ActAsync(ulong userId, BlackjackPlayerAction action)
    {
        if (!_seats.TryGetValue(userId, out var seat))
            return new BlackjackPlay(BlackjackStatus.NoHand);

        return await seat.RunAsync(async () =>
        {
            if (seat.Hand is not { } hand)
                return new BlackjackPlay(BlackjackStatus.NoHand);

            // Checked inside the gate: an action that waited on it while the server began stopping must change nothing.
            if (_stopped)
                return new BlackjackPlay(BlackjackStatus.Failed);

            var id = userId.ToString();
            if (!hand.Game.CanPlayerAct(hand.Player) || !Enum.IsDefined(action))
                return new BlackjackPlay(BlackjackStatus.NotAllowed, View(hand, (await casino.GetOrCreateCasinoUser(id)).Tokens));

            try
            {
                var extra = 0L;
                if (action == BlackjackPlayerAction.DoubleDown)
                {
                    // The second bet is taken before the card is drawn, so a double down the balance cannot cover never happens.
                    extra = hand.Player.Bet;
                    if (!await TryDebitAsync(id, hand.Id, extra))
                    {
                        var balance = (await casino.GetOrCreateCasinoUser(id)).Tokens;
                        return new BlackjackPlay(BlackjackStatus.InsufficientTokens, View(hand, balance), balance);
                    }
                    hand.Reserved += extra;
                    await logging.LogChannelAndFile($"{Log}: reserved {extra} more tokens for user {userId}, hand {hand.Id} (double down)");
                }

                try
                {
                    hand.Session.DoPlayerAction(userId, action);
                }
                catch when (extra > 0)
                {
                    hand.Reserved -= extra;
                    await ReleaseAsync(userId, hand.Id, extra);
                    throw;
                }
                hand.LastActionAt = time.GetUtcNow();
                // The money moved first, then the save: a crash between them leaves a bet above the saved hand, which the restore gives back.
                await SaveAsync(hand);

                if (hand.Game.CurrentPlayer is null)
                    return await FinishAsync(seat, hand, reason: action.ToString());

                var after = (await casino.GetOrCreateCasinoUser(id)).Tokens;
                return new BlackjackPlay(BlackjackStatus.Ok, View(hand, after), after);
            }
            catch (Exception ex)
            {
                await logging.LogChannelAndFile($"{Log}: ERROR on {action} for user {userId}, hand {hand.Id}: {ex}", ExtendedLogSeverity.Error);
                return new BlackjackPlay(BlackjackStatus.Failed);
            }
        });
    }

    /// <summary>Stands and settles every hand that got no action for <c>Casino.GameTimeoutMinutes</c>, so no bet stays reserved for long.</summary>
    public async Task SweepIdleHandsAsync()
    {
        if (_stopped)
            return;

        var now = time.GetUtcNow();
        foreach (var (userId, seat) in _seats)
        {
            if (seat.Hand is not { } candidate || now - candidate.LastActionAt < IdleTimeout)
                continue;

            try
            {
                await seat.RunAsync(async () =>
                {
                    // Rechecked inside the gate: the player may have acted or finished while the sweep waited.
                    if (_stopped || seat.Hand is not { } hand || time.GetUtcNow() - hand.LastActionAt < IdleTimeout)
                        return;
                    if (hand.Game.CanPlayerAct(hand.Player))
                    {
                        hand.Session.DoPlayerAction(userId, BlackjackPlayerAction.Stand);
                        await SaveAsync(hand);
                    }

                    await FinishAsync(seat, hand, reason: "timed out");
                });
            }
            catch (Exception ex)
            {
                await logging.LogChannelAndFile($"{Log}: ERROR settling the idle hand of user {userId}: {ex}", ExtendedLogSeverity.Error);
            }
        }
    }

    /// <summary>
    /// Refuses every new change (a deal or an action answers <see cref="BlackjackStatus.Failed"/>) and waits for the ones under
    /// way. The open hands, their saves and their bets in play stay as they are: the next start restores them. Called once, when
    /// the server stops.
    /// </summary>
    public async Task StopAsync()
    {
        _stopped = true;
        foreach (var seat in _seats.Values)
            await seat.RunAsync(() => Task.CompletedTask);
    }

    /// <summary>
    /// Puts a saved hand back before the casino takes requests, so the next action plays on and the idle timeout counts from now.
    /// The hand's bet in play must still be there and hold what the saved hand reserved: a bet above it (a double down whose save
    /// was lost to a crash) gives the surplus back; a hand whose bet is gone was already paid or given back and is dropped. A hand
    /// the saved actions had already ended is settled at once. Throws when the saved hand cannot be replayed or its bet is short;
    /// the caller drops it then, and its bet in play is given back.
    /// </summary>
    /// <param name="betsInPlay">Every bet in play, read at the start.</param>
    /// <returns>Whether the hand is open again, and the bets in play it still needs, as (game key, user): the give-back of bets nobody holds leaves them.</returns>
    internal async Task<(bool Open, IReadOnlyList<(string Game, string UserId)> Held)> RestoreAsync(BlackjackSave save, IReadOnlyList<Stake> betsInPlay)
    {
        var hand = Replay(save);
        var userId = save.UserId.ToString();
        var key = StakeKeys.Blackjack(save.HandId);

        var bet = betsInPlay.FirstOrDefault(s => s.Game == key && s.UserId == userId);
        if (bet is null)
        {
            await logging.LogChannelAndFile($"{Log}: dropped the saved hand {save.HandId} of user {userId}: its bet is no longer in play, so it was paid or given back", ExtendedLogSeverity.Warning);
            return (false, []);
        }

        if (bet.Amount < hand.Reserved)
            throw new InvalidOperationException($"The bet in play of hand {save.HandId} is {bet.Amount}, below the {hand.Reserved} the saved hand reserved");

        if (bet.Amount > hand.Reserved)
        {
            var surplus = bet.Amount - hand.Reserved;
            var given = await store.GiveBackAsync(userId, key, surplus);
            await logging.LogChannelAndFile($"{Log}: gave back {given} tokens to user {userId}, hand {save.HandId}: taken for an action the saved hand does not hold");
        }

        var seat = _seats.GetOrAdd(save.UserId, _ => new Seat());
        return await seat.RunAsync<(bool, IReadOnlyList<(string, string)>)>(async () =>
        {
            hand.LastActionAt = time.GetUtcNow();
            if (hand.Game.CurrentPlayer is null)
            {
                await FinishAsync(seat, hand, reason: "restored after a restart", atRestore: true);
                return (false, []);
            }

            if (seat.Hand is not null)
                throw new InvalidOperationException($"User {userId} already holds the hand {seat.Hand.Id}");

            seat.Hand = hand;
            await logging.LogChannelAndFile($"{Log}: restored hand {save.HandId} of user {userId}, bet {hand.Reserved}");
            return (true, [(key, userId)]);
        });
    }

    /// <summary>Deals the saved hand again and plays its actions into it. Throws when a saved action is refused.</summary>
    private OpenHand Replay(BlackjackSave save)
    {
        if (save.UserId == 0 || save.Bet < MinBet || save.Deck.Count < 4)
            throw new InvalidOperationException($"The saved hand {save.HandId} is not a valid hand");

        var hand = StartHand(save.HandId, save.UserId, save.Bet, new Blackjack(save.Deck));
        foreach (var action in save.Actions)
        {
            var played = hand.Game.GameData[hand.Player].Actions.Count;
            if (!Enum.IsDefined(action) || !hand.Game.CanPlayerAct(hand.Player))
                throw new InvalidOperationException($"The saved hand {save.HandId} cannot be replayed: {action} is refused");

            hand.Session.DoPlayerAction(save.UserId, action);
            if (hand.Game.GameData[hand.Player].Actions.Count == played)
                throw new InvalidOperationException($"The saved hand {save.HandId} cannot be replayed: {action} drew no card");
        }

        // A double down in the saved actions doubled the bet the same way it did the first time.
        hand.Reserved = hand.Player.Bet;
        hand.Saved = true;
        return hand;
    }

    private OpenHand StartHand(Guid handId, ulong userId, long bet, Blackjack game)
    {
        var session = new GameSession<Blackjack>(game, maxSeats: 1);
        if (!session.AddPlayer(userId, bet))
            throw new InvalidOperationException("The player could not take the seat.");
        // A solo table starts as soon as its one player is ready.
        session.SetPlayerReady(userId, true);
        if (game.State != GameState.InProgress)
            throw new InvalidOperationException($"The hand did not start: it is {game.State}.");
        return new OpenHand(handId, game, session, session.GetPlayer(userId)!, bet, time.GetUtcNow());
    }

    /// <summary>Plays the dealer, credits the bet plus the result and records the result as one <c>Game</c> transaction.</summary>
    private async Task<BlackjackPlay> FinishAsync(Seat seat, OpenHand hand, string reason, bool atRestore = false)
    {
        var userId = hand.Player.UserId;
        while (hand.Session.HasNextDealerAction())
            await hand.Session.DoNextDealerAction();

        var (_, net) = hand.Session.EndGame().Single();
        var credited = hand.Reserved + net;
        // The hand ends here whatever the settlement does: retrying it could pay twice.
        if (ReferenceEquals(seat.Hand, hand))
            seat.Hand = null;

        Settlement? settlement;
        try
        {
            settlement = await store.SettleAsync(userId.ToString(), StakeKeys.Blackjack(hand.Id), hand.Reserved, credited, net,
                new Dictionary<string, string> { ["game"] = hand.Game.Name });
        }
        catch (Exception ex)
        {
            await logging.LogChannelAndFile(
                $"{Log}: could not settle hand {hand.Id} of user {userId} ({reason}): owed {credited} tokens (bet {hand.Reserved}, result {net}), already taken from the balance. " +
                $"{WhatHappensToUnsettled(hand, atRestore, credited)} {ex.Message}",
                ExtendedLogSeverity.Error);
            return new BlackjackPlay(BlackjackStatus.Failed);
        }

        if (settlement is null)
        {
            await logging.LogChannelAndFile(
                $"{Log}: no bet in play to settle hand {hand.Id} of user {userId} ({reason}): nothing paid (bet {hand.Reserved}, credited {credited}, result {net})",
                ExtendedLogSeverity.Warning);
            await DeleteSaveAsync(hand);
            return new BlackjackPlay(BlackjackStatus.Failed);
        }

        if (settlement.LeftInPlay > 0)
            await logging.LogChannelAndFile($"{Log}: gave back {settlement.LeftInPlay} tokens left in play from an earlier game to user {userId}, hand {hand.Id}");

        await logging.LogChannelAndFile($"{Log}: settled hand {hand.Id} of user {userId} ({reason}): bet {hand.Reserved}, credited {credited}, result {net}");
        await DeleteSaveAsync(hand);
        return new BlackjackPlay(BlackjackStatus.Ok, View(hand, settlement.Balance, credited, net), settlement.Balance);
    }

    // Says what the next start does, which depends on whether the hand is saved and on whether this is that start.
    private static string WhatHappensToUnsettled(OpenHand hand, bool atRestore, long credited)
    {
        var above = Math.Max(0, credited - hand.Reserved);
        if (atRestore)
        {
            return $"The bet of {hand.Reserved} tokens is given back right after this restore, so credit the {above} tokens of winnings above it with /admin casino tokens-add if needed.";
        }

        return hand.Saved
            ? $"The bet stays in play and the hand stays saved: the next start pays it from the save ({credited} tokens), or, if it cannot, gives the bet of {hand.Reserved} tokens back and logs the winnings owed ({above} tokens above the bet). Check the balance first, then credit them with /admin casino tokens-add if needed."
            : $"The bet stays in play and the hand is not saved: the next start gives the bet of {hand.Reserved} tokens back only, so credit the {above} tokens of winnings above it with /admin casino tokens-add after that start if needed.";
    }

    /// <summary>
    /// Saves the hand as it is: how it was dealt and the actions since. A failure is logged and the next change saves it again;
    /// a hand that ends in the same call is paid either way, since its bet in play makes the payment happen once.
    /// </summary>
    private async Task SaveAsync(OpenHand hand)
    {
        try
        {
            var actions = hand.Game.GameData[hand.Player].Actions.ToList();
            var save = new BlackjackSave(hand.Id, hand.Player.UserId, hand.StartingBet, hand.Game.DealtDeck, actions);
            await saves.SaveAsync(GameKeys.Blackjack(hand.Id), save, time.GetUtcNow());
            hand.Saved = true;
        }
        catch (Exception ex)
        {
            hand.Saved = false;
            await logging.LogChannelAndFile($"{Log}: ERROR saving hand {hand.Id} of user {hand.Player.UserId}: {ex}", ExtendedLogSeverity.Error);
        }
    }

    // The hand is paid: a save left behind finds no bet in play at the next start and is dropped.
    private async Task DeleteSaveAsync(OpenHand hand)
    {
        try
        {
            await saves.DeleteAsync(GameKeys.Blackjack(hand.Id));
        }
        catch (Exception ex)
        {
            await logging.LogChannelAndFile($"{Log}: ERROR deleting the saved hand {hand.Id} of user {hand.Player.UserId}: {ex}", ExtendedLogSeverity.Error);
        }
    }

    /// <summary>Takes the bet from the balance and records it as the hand's bet in play, in one transaction.</summary>
    private async Task<bool> TryDebitAsync(string userId, Guid handId, long amount)
    {
        await casino.GetOrCreateCasinoUser(userId);
        return await store.TryDebitAsync(userId, StakeKeys.Blackjack(handId), amount);
    }

    // Best effort: the hand is already gone, so a failure is logged with the amount instead of thrown.
    private async Task ReleaseAsync(ulong userId, Guid handId, long amount)
    {
        try
        {
            var given = await store.GiveBackAsync(userId.ToString(), StakeKeys.Blackjack(handId), amount);
            if (given == 0)
            {
                await logging.LogChannelAndFile($"{Log}: no bet in play to give back {amount} tokens to user {userId}, hand {handId}", ExtendedLogSeverity.Warning);
                return;
            }

            await logging.LogChannelAndFile($"{Log}: gave back {given} tokens to user {userId}, hand {handId}");
        }
        catch (Exception ex)
        {
            await logging.LogChannelAndFile(
                $"{Log}: could not give back {amount} tokens to user {userId}, hand {handId}: {ex.Message}. The bet stays in play and is given back at the next start.",
                ExtendedLogSeverity.Error);
        }
    }

    private static BlackjackHandView View(OpenHand hand, long balance, long credited = 0, long net = 0)
    {
        var game = hand.Game;
        var finished = game.IsCompleted;
        var dealer = finished ? game.DealerCards.ToList() : game.DealerCards.Take(1).ToList();
        var allowed = new List<BlackjackPlayerAction>();
        if (!finished && game.CanPlayerAct(hand.Player))
        {
            allowed.Add(BlackjackPlayerAction.Hit);
            allowed.Add(BlackjackPlayerAction.Stand);
            if (balance >= hand.Player.Bet)
                allowed.Add(BlackjackPlayerAction.DoubleDown);
        }

        return new BlackjackHandView(
            hand.Id,
            hand.Player.Bet,
            game.GameData[hand.Player].PlayerCards.ToList(),
            game.GetPlayerValue(hand.Player),
            dealer,
            BlackjackHelper.CalculateHandValue(dealer),
            finished,
            finished ? hand.Player.Result : GamePlayerResult.NoResult,
            credited,
            net,
            allowed);
    }

    private sealed class Seat
    {
        private readonly SemaphoreSlim _gate = new(1, 1);

        public OpenHand? Hand { get; set; }

        public async Task<T> RunAsync<T>(Func<Task<T>> work)
        {
            await _gate.WaitAsync();
            try
            {
                return await work();
            }
            finally
            {
                _gate.Release();
            }
        }

        public Task RunAsync(Func<Task> work) => RunAsync(async () =>
        {
            await work();
            return true;
        });
    }

    private sealed class OpenHand(Guid id, Blackjack game, GameSession<Blackjack> session, DiscordGamePlayer player, long reserved, DateTimeOffset startedAt)
    {
        public Guid Id { get; } = id;

        /// <summary>The bet the hand was dealt with, before any double down.</summary>
        public long StartingBet { get; } = reserved;

        /// <summary>Whether the last save of the hand worked, so the next start can pay it. A restored hand comes from a save.</summary>
        public bool Saved { get; set; }
        public Blackjack Game { get; } = game;
        public GameSession<Blackjack> Session { get; } = session;
        public DiscordGamePlayer Player { get; } = player;

        /// <summary>Tokens taken from the balance for this hand: the bet, doubled by a double down.</summary>
        public long Reserved { get; set; } = reserved;
        public DateTimeOffset LastActionAt { get; set; } = startedAt;
    }
}
