using CasinoWeb.Data;
using DiscordBot.Services.Logging;

namespace CasinoWeb.Tables;

/// <summary>
/// One table: its seats, watchers, the hand being played and the clocks around it. Every change runs through one gate, so
/// two calls can never act on the same hand at once, and the pushes to clients leave in the order the changes happened.
/// Time moves only when <see cref="TickAsync"/> is called, so tests drive it with a fake clock.
/// </summary>
/// <param name="seatReleased">Called, inside the gate, when a user's seat goes away for any reason.</param>
public sealed class Table(
    int id,
    TableStakes stakes,
    ITableGame game,
    TableLedger ledger,
    GameSaves saves,
    TimeProvider time,
    ITableNotifier notifier,
    ILoggingService logging,
    Action<ulong> seatReleased)
{
    private readonly string Log = TableKinds.LogPrefix(game.Kind);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TableSeat?[] _seats = new TableSeat?[game.MaxSeats];
    private readonly HashSet<ulong> _watchers = [];
    private readonly List<ulong> _removed = [];
    private ActiveHand? _hand;
    private int _handNumber;
    private int _aiCount;
    private int? _turnSeat;
    private DateTimeOffset? _turnDeadline;
    private DateTimeOffset? _nextHandAt;
    private volatile bool _closed;
    private volatile bool _stopping;
    private volatile bool _rowDeleted;
    private bool _saveFailing;
    private volatile TableSummary _summary = new(id, game.Kind, stakes, 0, game.MaxSeats, false);

    public int Id => id;

    public TableGameKind Kind => game.Kind;

    public TableStakes Stakes => stakes;

    public bool Closed => _closed;

    public TableSummary Summary => _summary;

    /// <summary>The summary last sent to the lobby; owned by <see cref="TableService"/>.</summary>
    internal TableSummary? PublishedSummary { get; set; }

    #region Seats

    public Task<TableResult> SitAsync(ulong userId, string name, int? seatNumber) => RunAsync(async () =>
    {
        if (_stopping)
        {
            return new TableResult(TableStatus.Closed);
        }

        if (Closed)
        {
            return new TableResult(TableStatus.NoSuchTable);
        }

        var free = Enumerable.Range(0, _seats.Length).Where(IsFree).ToList();
        if (free.Count == 0)
        {
            return new TableResult(TableStatus.TableFull);
        }

        var seat = free[0];
        if (seatNumber is { } wanted)
        {
            if (wanted < 0 || wanted >= _seats.Length)
            {
                return new TableResult(TableStatus.NoSuchSeat);
            }

            if (!free.Contains(wanted))
            {
                return new TableResult(TableStatus.SeatTaken);
            }

            seat = wanted;
        }

        try
        {
            if (await ledger.GetBalanceAsync(userId) < game.MinBalance)
            {
                return new TableResult(TableStatus.BelowMinimum);
            }
        }
        catch (Exception ex)
        {
            await logging.LogChannelAndFile($"{Log}: ERROR reading the balance of user {userId} to sit at table {id}: {ex.Message}", ExtendedLogSeverity.Error);
            return new TableResult(TableStatus.Failed);
        }

        _seats[seat] = new TableSeat(seat, userId, name);
        await SaveAndPushAsync();
        return new TableResult(TableStatus.Ok, BuildView(userId));
    });

    /// <summary>The player leaves; a hand they are in folds for them and what they put in stays in the pot.</summary>
    public Task<TableResult> LeaveAsync(ulong userId) => RunAsync(async () =>
    {
        if (_stopping)
        {
            return new TableResult(TableStatus.Closed);
        }

        if (SeatOf(userId) is not { } seat)
        {
            return new TableResult(TableStatus.NotSeated);
        }

        RemoveSeat(seat);
        await AfterChangeAsync(resetClock: false);
        await SaveAndPushAsync();
        return new TableResult(TableStatus.Ok);
    });

    public Task<TableResult> AddAiAsync(ulong userId) => RunAsync(async () =>
    {
        if (_stopping)
        {
            return new TableResult(TableStatus.Closed);
        }

        if (Closed)
        {
            return new TableResult(TableStatus.NoSuchTable);
        }

        var free = Enumerable.Range(0, _seats.Length).Where(IsFree).ToList();
        if (free.Count == 0)
        {
            return new TableResult(TableStatus.TableFull);
        }

        _aiCount++;
        _seats[free[0]] = new TableSeat(free[0], null, $"AI {_aiCount}");
        await SaveAndPushAsync();
        return new TableResult(TableStatus.Ok, BuildView(userId));
    });

    public Task<TableResult> RemoveAiAsync(ulong userId) => RunAsync(async () =>
    {
        if (_stopping)
        {
            return new TableResult(TableStatus.Closed);
        }

        if (Closed || _seats.LastOrDefault(s => s is { IsAi: true }) is not { } seat)
        {
            return new TableResult(TableStatus.NoAiSeat);
        }

        RemoveSeat(seat);
        await AfterChangeAsync(resetClock: false);
        await SaveAndPushAsync();
        return new TableResult(TableStatus.Ok, BuildView(userId));
    });

    /// <summary>A user's connections all dropped (<paramref name="away"/>) or one came back.</summary>
    public Task SetAwayAsync(ulong userId, bool away) => RunAsync(async () =>
    {
        if (_stopping || SeatOf(userId) is not { } seat || (seat.AwayAt is not null) == away)
        {
            return;
        }

        var now = time.GetUtcNow();
        seat.AwayAt = away ? now : null;
        // A restored table waits without a turn clock for the player whose turn it is: it starts when they are back.
        if (!away && _turnDeadline is null && game.IsRunning && game.SeatToAct == seat.Number)
        {
            _turnSeat = seat.Number;
            _turnDeadline = now + TableRules.TurnTime;
        }

        await PushAsync();
    });

    public Task<TableResult> WatchAsync(ulong userId) => RunAsync(() =>
    {
        if (Closed)
        {
            return Task.FromResult(new TableResult(TableStatus.NoSuchTable));
        }

        _watchers.Add(userId);
        return Task.FromResult(new TableResult(TableStatus.Ok, BuildView(userId)));
    });

    public Task UnwatchAsync(ulong userId) => RunAsync(() =>
    {
        _watchers.Remove(userId);
        return Task.CompletedTask;
    });

    public Task<TableView> ViewAsync(ulong userId) => RunAsync(() => Task.FromResult(BuildView(userId)));

    #endregion

    #region Playing

    public Task<TableResult> ActAsync(ulong userId, TableAction action) => RunAsync(async () =>
    {
        if (_stopping)
        {
            return new TableResult(TableStatus.Closed);
        }

        if (SeatOf(userId) is not { } seat)
        {
            return new TableResult(TableStatus.NotSeated);
        }

        var quote = game.Price(seat.Number, action);
        if (!quote.Allowed)
        {
            return new TableResult(TableStatus.Refused, BuildView(userId), quote.Refusal);
        }

        var hand = _hand!;
        if (quote.Cost > 0)
        {
            switch (await ledger.TryTakeAsync(game.Kind, userId, quote.Cost, id, hand.Number))
            {
                case TakeResult.Insufficient:
                    return await LowerStakeAsync(seat);
                case TakeResult.Failed:
                    return new TableResult(TableStatus.Failed, BuildView(userId));
            }
        }

        if (!game.Act(seat.Number, action))
        {
            // The rules allowed it a moment ago: the tokens are given back so nothing is lost to a bug.
            if (quote.Cost > 0)
            {
                await ledger.GiveBackAsync(game.Kind, userId, quote.Cost, id, hand.Number);
            }

            await logging.LogChannelAndFile($"{Log}: ERROR {Where(hand.Number)}: the rules refused {action.Kind} for user {userId} after pricing it", ExtendedLogSeverity.Error);
            return new TableResult(TableStatus.Failed, BuildView(userId));
        }

        hand.Participants[seat.Number].Reserved += quote.Cost;
        seat.MissedTurns = 0;
        await AfterChangeAsync(resetClock: true);
        await SaveAndPushAsync();
        return new TableResult(TableStatus.Ok, BuildView(userId));
    });

    /// <summary>The balance no longer covers the action: the player's stake shrinks to what is left and the new options go back to them.</summary>
    private async Task<TableResult> LowerStakeAsync(TableSeat seat)
    {
        var userId = seat.UserId!.Value;
        long balance;
        try
        {
            balance = await ledger.GetBalanceAsync(userId);
        }
        catch (Exception ex)
        {
            await logging.LogChannelAndFile($"{Log}: ERROR reading the balance of user {userId}, table {id}: {ex.Message}", ExtendedLogSeverity.Error);
            return new TableResult(TableStatus.Failed, BuildView(userId));
        }

        game.LimitStake(seat.Number, balance);
        await logging.LogChannelAndFile($"{Log}: user {userId} cannot cover the action, {Where(_hand!.Number)}: balance {balance}");
        await AfterChangeAsync(resetClock: false);
        await SaveAndPushAsync();
        return new TableResult(TableStatus.Refused, BuildView(userId), TableRefusal.InsufficientBalance);
    }

    /// <summary>
    /// Moves time forward: stands up players whose grace ran out, plays an AI seat or a missed turn (one move per call),
    /// and deals the next hand once the pause after the last one is over.
    /// </summary>
    /// <param name="casinoOpen">False while the casino is closed: nothing new is dealt.</param>
    public Task TickAsync(bool casinoOpen) => RunAsync(async () =>
    {
        if (Closed || _stopping)
        {
            return;
        }

        var now = time.GetUtcNow();
        var changed = false;
        foreach (var seat in _seats.ToArray())
        {
            if (seat is { UserId: not null, AwayAt: { } away } && now - away >= TableRules.Grace)
            {
                RemoveSeat(seat);
                changed = true;
            }
        }

        // A finished hand whose save failed was not paid: the settlement is tried again before anything else happens at the table.
        var seatsChanged = changed;
        changed |= IsUnsettled;
        if (changed)
        {
            await AfterChangeAsync(resetClock: false);
            if (Closed)
            {
                await SaveAndPushAsync();
                return;
            }

            // The save failed again: that was this tick's one attempt. Only a seat that stood up is news to the clients.
            if (IsUnsettled)
            {
                if (seatsChanged)
                {
                    await PushAsync();
                }

                return;
            }
        }

        var acted = false;
        if (game.IsRunning && game.SeatToAct is { } turn)
        {
            var actor = _seats[turn];
            if (actor is null)
            {
                game.Forfeit(turn);
                acted = true;
            }
            else if (actor.IsAi)
            {
                game.Act(turn, game.AiAction(turn));
                acted = true;
            }
            else if (_turnDeadline <= now)
            {
                game.Act(turn, game.TimeoutAction(turn));
                actor.MissedTurns++;
                if (actor.MissedTurns >= TableRules.MaxMissedTurns)
                {
                    actor.StandUpAfterHand = true;
                }

                acted = true;
            }
        }
        else if (!game.IsRunning && !IsUnsettled && casinoOpen && (_nextHandAt is null || now >= _nextHandAt))
        {
            var before = _handNumber;
            await StartHandAsync();
            acted = _handNumber != before;
        }

        if (changed || acted)
        {
            await AfterChangeAsync(resetClock: acted);
            await SaveAndPushAsync();
        }
    });

    private async Task StartHandAsync()
    {
        var candidates = new List<(TableSeat Seat, long Stake)>();
        foreach (var seat in _seats)
        {
            if (seat is null)
            {
                continue;
            }

            if (seat.IsAi)
            {
                candidates.Add((seat, game.MaxStake));
            }
            else if (seat.AwayAt is null && !seat.StandUpAfterHand)
            {
                long balance;
                try
                {
                    balance = await ledger.GetBalanceAsync(seat.UserId!.Value);
                }
                catch (Exception ex)
                {
                    await logging.LogChannelAndFile($"{Log}: ERROR reading the balance of user {seat.UserId}, table {id}: {ex.Message}", ExtendedLogSeverity.Error);
                    return;
                }

                if (balance >= game.MinBalance)
                {
                    candidates.Add((seat, Math.Min(balance, game.MaxStake)));
                }
            }
        }

        var number = _handNumber + 1;
        while (candidates.Count >= game.MinPlayers && (!game.NeedsHuman || candidates.Any(c => !c.Seat.IsAi)))
        {
            var debits = game.Deal([.. candidates.Select(c => new DealtSeat(c.Seat.Number, c.Stake))]);
            var taken = new List<(ulong UserId, int Seat, long Amount)>();
            TableSeat? failed = null;
            foreach (var (seatNumber, amount) in debits)
            {
                var seat = _seats[seatNumber]!;
                if (seat.IsAi)
                {
                    continue;
                }

                if (await ledger.TryTakeAsync(game.Kind, seat.UserId!.Value, amount, id, number) != TakeResult.Taken)
                {
                    failed = seat;
                    break;
                }

                taken.Add((seat.UserId.Value, seatNumber, amount));
            }

            if (failed is not null)
            {
                // A blind the balance can no longer cover (spent in Discord meanwhile): that player sits this hand out.
                game.Cancel();
                foreach (var (userId, _, amount) in taken)
                {
                    await ledger.GiveBackAsync(game.Kind, userId, amount, id, number);
                }

                candidates.RemoveAll(c => c.Seat == failed);
                continue;
            }

            var hand = new ActiveHand(number);
            foreach (var (seat, _) in candidates)
            {
                hand.Participants[seat.Number] = new Participant(seat.Number, seat.UserId);
            }

            foreach (var (_, seatNumber, amount) in taken)
            {
                hand.Participants[seatNumber].Reserved = amount;
            }

            _hand = hand;
            _handNumber = number;
            _nextHandAt = null;
            _turnSeat = null;
            return;
        }
    }

    /// <summary>Runs after every change: settles a finished hand, keeps the turn clock and closes an abandoned table.</summary>
    private async Task AfterChangeAsync(bool resetClock)
    {
        if (!HasHuman && game.IsRunning)
        {
            FinishWithAiOnly();
        }

        if (_hand is { Settled: false } hand && !game.IsRunning)
        {
            await SettleAsync(hand);
        }

        if (game.IsRunning)
        {
            var seat = game.SeatToAct;
            if (resetClock || seat != _turnSeat)
            {
                _turnSeat = seat;
                _turnDeadline = time.GetUtcNow() + TableRules.TurnTime;
            }
        }

        // An unpaid hand keeps its table open until the next tick has paid it.
        if (!HasHuman && !Closed && !IsUnsettled)
        {
            Close();
        }
    }

    /// <summary>Nobody human is left to play: the AI seats check and call the hand down, so what the leavers put in is settled.</summary>
    private void FinishWithAiOnly()
    {
        for (var guard = 0; guard < 1000 && game.IsRunning; guard++)
        {
            var seat = game.SeatToAct!.Value;
            if (_seats[seat] is not { IsAi: true })
            {
                game.Forfeit(seat);
            }
            else
            {
                game.Act(seat, game.AiAction(seat));
            }
        }
    }

    /// <summary>
    /// Saves the finished hand, then credits each human player their winnings and records the net result of everyone who put
    /// tokens in. The save comes first, so a restart after a payment finds the hand finished; when it fails nobody is paid, the
    /// hand stays unsettled and the next tick tries again.
    /// </summary>
    private async Task SettleAsync(ActiveHand hand)
    {
        if (!await PersistAsync())
        {
            return;
        }

        hand.Settled = true;
        var winnings = game.Winnings;
        foreach (var participant in hand.Participants.Values)
        {
            if (participant.UserId is { } userId && participant.Reserved > 0)
            {
                await ledger.SettleAsync(game.Kind, userId, winnings?.GetValueOrDefault(participant.Seat) ?? 0, participant.Reserved, game.Name, id, hand.Number);
            }
        }

        _turnSeat = null;
        _turnDeadline = null;
        _nextHandAt = time.GetUtcNow() + TableRules.BetweenHands;

        foreach (var seat in _seats.ToArray())
        {
            if (seat is { StandUpAfterHand: true })
            {
                RemoveSeat(seat);
            }
        }
    }

    #endregion

    /// <summary>
    /// The server is stopping: the table refuses every further change once the ones under way have finished, and saves itself
    /// once more. Nothing is given back and the table is not closed: its hand and the bets in play are what the next start restores.
    /// </summary>
    public Task StopAsync() => RunAsync(async () =>
    {
        _stopping = true;
        if (!await PersistAsync())
        {
            await logging.LogChannelAndFile(
                $"{Log}: ERROR table {id} could not be saved at the stop: the next start restores its last saved state and reconciles it with the bets in play.", ExtendedLogSeverity.Error);
        }
    });

    #region Restoring

    /// <summary>A running hand saved longer ago than this is cancelled at the restore: its players have long gone.</summary>
    internal static readonly TimeSpan MaxHandAge = TimeSpan.FromMinutes(10);

    /// <summary>What a restored table holds: who sits there, and the bets in play that its unpaid hand still needs.</summary>
    /// <param name="Members">The seated users, who all start away.</param>
    /// <param name="Held">The bets of the hand being played or waiting to be paid, as (game key, user): the start-up give-back leaves them.</param>
    internal sealed record Restoration(IReadOnlyList<ulong> Members, IReadOnlyList<(string Game, string UserId)> Held);

    /// <summary>
    /// Puts a saved table back, on a table just built with the same id and stakes. Throws, with nothing changed and no token moved,
    /// when the snapshot is inconsistent or its hand cannot be replayed. Then it reconciles the running hand with the bets in
    /// play, pays a finished hand nobody was paid for, and saves the result. Every human seat starts away, counted from now.
    /// </summary>
    /// <param name="savedAt">When the snapshot was written.</param>
    /// <param name="betsInPlay">Every bet in play, read at the start.</param>
    internal Task<Restoration> RestoreAsync(TableSnapshot saved, DateTimeOffset savedAt, IReadOnlyList<Stake> betsInPlay) => RunAsync(async () =>
    {
        CheckSaved(saved);
        game.Restore(saved.Game);
        CheckGame(saved);

        var now = time.GetUtcNow();
        foreach (var seat in saved.Seats)
        {
            _seats[seat.Number] = new TableSeat(seat.Number, seat.UserId, seat.Name)
            {
                AwayAt = seat.UserId is null ? null : now,
                MissedTurns = seat.MissedTurns,
                StandUpAfterHand = seat.StandUpAfterHand,
            };
        }

        _handNumber = saved.HandNumber;
        _aiCount = saved.AiCount;
        if (saved.Hand is { } hand)
        {
            _hand = new ActiveHand(hand.Number) { Settled = hand.Settled };
            foreach (var participant in hand.Participants)
            {
                _hand.Participants[participant.Seat] = new Participant(participant.Seat, participant.UserId) { Reserved = participant.Reserved };
            }
        }

        // No deadline runs for the turn in progress: it starts when its player is back (see SetAwayAsync).
        _turnSeat = game.SeatToAct;
        _turnDeadline = null;
        if (game.IsRunning)
        {
            await ReconcileAsync(now - savedAt, betsInPlay);
        }

        // The next deal waits for the players to be back.
        _nextHandAt = game.IsRunning ? null : now + TableRules.BetweenHands;

        // Pays a finished hand nobody was paid for, and closes a table no human is left at.
        await AfterChangeAsync(resetClock: false);
        await PersistAsync();
        RefreshSummary();
        await logging.LogChannelAndFile(
            $"{Log}: restored table {id}: {_seats.Count(s => s?.UserId is not null)} players, {_seats.Count(s => s is { IsAi: true })} AI seats, " +
            $"hand {_hand?.Number ?? 0} {(game.IsRunning ? "running" : IsUnsettled ? "finished, not paid" : "over")}{(Closed ? ", the table closed" : string.Empty)}");

        var members = _seats.Where(s => s?.UserId is not null).Select(s => s!.UserId!.Value).ToList();
        var held = _hand is { Settled: false } open
            ? open.Participants.Values.Where(p => p.UserId is not null).Select(p => (StakeKeys.Table(game.Kind, id, open.Number), p.UserId!.Value.ToString())).ToList()
            : [];
        return new Restoration(members, held);
    });

    private void CheckSaved(TableSnapshot saved)
    {
        if (saved.Id != id || saved.Kind != game.Kind || saved.Stakes != stakes)
        {
            throw new InvalidOperationException($"The saved table is {saved.Kind} table {saved.Id} with stakes {saved.Stakes}, not {game.Kind} table {id} with {stakes}");
        }

        if (saved.Seats.Any(s => s.Number < 0 || s.Number >= _seats.Length) || saved.Seats.Select(s => s.Number).Distinct().Count() != saved.Seats.Count)
        {
            throw new InvalidOperationException("The saved seats are outside the table or share a number");
        }

        var users = saved.Seats.Where(s => s.UserId is not null).Select(s => s.UserId).ToList();
        if (users.Distinct().Count() != users.Count)
        {
            throw new InvalidOperationException("The saved table seats a user twice");
        }

        if (saved.Hand is { } hand
            && (hand.Number < 1 || hand.Number > saved.HandNumber
                || hand.Participants.Any(p => p.Seat < 0 || p.Seat >= _seats.Length || p.Reserved < 0)
                || hand.Participants.Select(p => p.Seat).Distinct().Count() != hand.Participants.Count))
        {
            throw new InvalidOperationException("The saved hand does not fit the table");
        }
    }

    /// <summary>The replayed game and the table's own part of the snapshot must tell the same story.</summary>
    private void CheckGame(TableSnapshot saved)
    {
        var finished = saved.Hand?.Finished ?? true;
        if (finished == game.IsRunning)
        {
            throw new InvalidOperationException($"The saved hand says {(finished ? "finished" : "running")}, the replayed one is {(game.IsRunning ? "running" : "over")}");
        }

        if (game.IsRunning && !saved.Hand!.Participants.Any(p => p.Seat == game.SeatToAct))
        {
            throw new InvalidOperationException("The player to act is not among the saved participants");
        }
    }

    /// <summary>
    /// A saved running hand against the bets in play. The money moves first and the save follows, so a bet above what the hand
    /// holds is an action the save never recorded (given back), and a bet below it means the money has moved on without the
    /// game: the hand is cancelled and what is left of its bets given back. So is a hand saved too long ago.
    /// </summary>
    private async Task ReconcileAsync(TimeSpan age, IReadOnlyList<Stake> betsInPlay)
    {
        var hand = _hand!;
        var key = StakeKeys.Table(game.Kind, id, hand.Number);
        long InPlay(ulong user) => betsInPlay.FirstOrDefault(s => s.Game == key && s.UserId == user.ToString())?.Amount ?? 0;
        var humans = hand.Participants.Values.Where(p => p.UserId is not null).ToList();

        string? reason = null;
        if (age > MaxHandAge)
        {
            reason = $"it was saved {(int)age.TotalMinutes} minutes ago, more than {(int)MaxHandAge.TotalMinutes}";
        }
        else if (humans.FirstOrDefault(p => InPlay(p.UserId!.Value) < p.Reserved) is { } missing)
        {
            reason = $"user {missing.UserId} has {InPlay(missing.UserId!.Value)} tokens in play, the saved hand holds {missing.Reserved}";
        }

        if (reason is not null)
        {
            foreach (var participant in humans.Where(p => InPlay(p.UserId!.Value) > 0))
            {
                await ledger.GiveBackAsync(game.Kind, participant.UserId!.Value, InPlay(participant.UserId.Value), id, hand.Number);
            }

            game.Cancel();
            _hand = null;
            _turnSeat = null;
            await logging.LogChannelAndFile($"{Log}: {Where(hand.Number)} cancelled at the restore: {reason}. The bets in play were given back.", ExtendedLogSeverity.Warning);
            return;
        }

        foreach (var participant in humans.Where(p => InPlay(p.UserId!.Value) > p.Reserved))
        {
            await ledger.GiveBackAsync(game.Kind, participant.UserId!.Value, InPlay(participant.UserId.Value) - participant.Reserved, id, hand.Number);
        }
    }

    #endregion

    #region Helpers

    /// <summary>A finished hand that was not paid yet because its save failed.</summary>
    private bool IsUnsettled => _hand is { Settled: false } && !game.IsRunning;

    private bool HasHuman => _seats.Any(s => s?.UserId is not null);

    // A seat of the running hand stays reserved after its player left, so its cards are never shown to someone who sits there.
    private bool IsFree(int seat) => _seats[seat] is null && !(game.IsRunning && _hand!.Participants.ContainsKey(seat));

    private TableSeat? SeatOf(ulong userId) => Array.Find(_seats, s => s?.UserId == userId);

    private string Where(int handNumber) => $"table {id}, hand {handNumber}";

    private void RemoveSeat(TableSeat seat)
    {
        _seats[seat.Number] = null;
        if (seat.UserId is { } userId)
        {
            _removed.Add(userId);
            seatReleased(userId);
        }

        if (game.IsRunning && _hand!.Participants.ContainsKey(seat.Number))
        {
            game.Forfeit(seat.Number);
        }
    }

    private void Close()
    {
        _closed = true;
        foreach (var seat in _seats.ToArray())
        {
            if (seat is null)
            {
                continue;
            }

            _seats[seat.Number] = null;
            if (seat.UserId is { } userId)
            {
                _removed.Add(userId);
                seatReleased(userId);
            }
        }
    }

    /// <summary>The whole table as it is saved. Call it inside the gate.</summary>
    public TableSnapshot Snapshot() => new(
        id,
        stakes,
        [.. _seats.OfType<TableSeat>().Select(s => new SeatSnapshot(s.Number, s.UserId, s.Name, s.MissedTurns, s.StandUpAfterHand))],
        _handNumber,
        _aiCount,
        _hand is null
            ? null
            : new HandSnapshot(
                _hand.Number,
                [.. _hand.Participants.Values.OrderBy(p => p.Seat).Select(p => new ParticipantSnapshot(p.Seat, p.UserId, p.Reserved))],
                !game.IsRunning,
                _hand.Settled),
        game.Snapshot(),
        game.Kind);

    /// <summary>
    /// Writes the table's saved state, or deletes it once the table is closed. A failure is logged when it starts (not on each
    /// retry): the next change writes the whole table again.
    /// </summary>
    /// <returns>Whether the store has the table as it is now.</returns>
    private async Task<bool> PersistAsync()
    {
        if (_closed && _rowDeleted)
        {
            return true;
        }

        try
        {
            if (_closed)
            {
                await saves.DeleteAsync(GameKeys.Table(game.Kind, id));
                _rowDeleted = true;
            }
            else
            {
                await saves.SaveAsync(GameKeys.Table(game.Kind, id), Snapshot(), time.GetUtcNow());
            }
        }
        catch (Exception ex)
        {
            if (!_saveFailing)
            {
                _saveFailing = true;
                await logging.LogChannelAndFile(
                    $"{Log}: ERROR saving table {id}: {ex.Message}. The next change saves it again; a finished hand is not paid until it is saved.", ExtendedLogSeverity.Error);
            }

            return false;
        }

        if (_saveFailing)
        {
            _saveFailing = false;
            await logging.LogChannelAndFile($"{Log}: table {id} is saved again");
        }

        return true;
    }

    /// <summary>The table is closed but its saved row could not be deleted yet; <see cref="TableService"/> retries on each tick.</summary>
    internal bool RowDeletePending => _closed && !_rowDeleted;

    internal Task RetryDeleteAsync() => RunAsync(async () =>
    {
        if (RowDeletePending)
        {
            await PersistAsync();
        }
    });

    private async Task SaveAndPushAsync()
    {
        await PersistAsync();
        await PushAsync();
    }

    private void RefreshSummary() => _summary = new TableSummary(id, game.Kind, stakes, _seats.Count(s => s is not null), game.MaxSeats, game.IsRunning);

    private async Task PushAsync()
    {
        RefreshSummary();

        var views = new Dictionary<ulong, TableView?>();
        foreach (var userId in _removed)
        {
            views[userId] = null;
        }

        _removed.Clear();
        if (Closed)
        {
            foreach (var watcher in _watchers)
            {
                views[watcher] = null;
            }

            _watchers.Clear();
        }
        else
        {
            foreach (var userId in _watchers)
            {
                views[userId] = BuildView(userId);
            }

            foreach (var seat in _seats)
            {
                if (seat?.UserId is { } userId)
                {
                    views[userId] = BuildView(userId);
                }
            }
        }

        if (views.Count == 0)
        {
            return;
        }

        try
        {
            await notifier.TableUpdatedAsync(id, views);
        }
        catch (Exception ex)
        {
            // A client that cannot be reached must not stop the game.
            await logging.LogChannelAndFile($"{Log}: ERROR pushing table {id}: {ex.Message}", ExtendedLogSeverity.Error);
        }
    }

    private TableView BuildView(ulong viewer)
    {
        var mine = SeatOf(viewer);
        // The cards are the viewer's own only when the same user was dealt that seat.
        int? handSeat = mine is not null && _hand is { } hand && hand.Participants.TryGetValue(mine.Number, out var participant) && participant.UserId == viewer
            ? mine.Number
            : null;
        var now = time.GetUtcNow();
        int? SecondsUntil(DateTimeOffset? at) => at is null ? null : (int)Math.Max(0, Math.Ceiling((at.Value - now).TotalSeconds));

        var seats = _seats.OfType<TableSeat>()
            .Select(s => new TableSeatView(s.Number, s.UserId, s.Name, s.IsAi, s.AwayAt is not null))
            .ToList();
        return new TableView(
            id,
            game.Kind,
            stakes,
            game.MaxSeats,
            seats,
            game.IsRunning,
            game.View(handSeat),
            game.IsRunning ? _turnSeat : null,
            game.IsRunning ? SecondsUntil(_turnDeadline) : null,
            game.IsRunning ? null : SecondsUntil(_nextHandAt),
            mine?.Number);
    }

    private async Task<T> RunAsync<T>(Func<Task<T>> work)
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

    private Task RunAsync(Func<Task> work) => RunAsync(async () =>
    {
        await work();
        return true;
    });

    #endregion

    private sealed class TableSeat(int number, ulong? userId, string name)
    {
        public int Number { get; } = number;

        /// <summary><c>null</c> for an AI seat.</summary>
        public ulong? UserId { get; } = userId;

        public string Name { get; } = name;

        public bool IsAi => UserId is null;

        public DateTimeOffset? AwayAt { get; set; }

        public int MissedTurns { get; set; }

        public bool StandUpAfterHand { get; set; }
    }

    private sealed class ActiveHand(int number)
    {
        public int Number { get; } = number;

        public Dictionary<int, Participant> Participants { get; } = [];

        public bool Settled { get; set; }
    }

    private sealed class Participant(int seat, ulong? userId)
    {
        public int Seat { get; } = seat;

        public ulong? UserId { get; } = userId;

        /// <summary>The tokens taken from the balance for this hand.</summary>
        public long Reserved { get; set; }
    }
}
