using System.Collections.Concurrent;
using CasinoWeb.Configuration;
using CasinoWeb.Data;
using DiscordBot.Services.Fun.Casino;
using DiscordBot.Services.Logging;
using DiscordBot.Settings;
using Microsoft.Extensions.Options;

namespace CasinoWeb.Tables;

/// <summary>
/// The registry of the open tables of every game: lobby summaries, one seat per member across all games, at most
/// <see cref="TableRules.MaxTables"/> tables in all.
/// The rules of what happens at a table live in <see cref="Table"/>; this class finds the table of a user and tells clients
/// when the lobby changed.
/// </summary>
public sealed class TableService(
    TableLedger ledger,
    GameSaves saves,
    BotSettings settings,
    IOptions<CasinoHostOptions> options,
    TimeProvider time,
    ILoggingService logging,
    PresenceTracker presence,
    ITableNotifier notifier,
    Func<TableGameKind, TableStakes, ITableGame> newGame)
{
    private readonly ConcurrentDictionary<int, Table> _tables = new();

    // Closed tables whose saved row could not be deleted: a stale row would bring the table back at the next restore.
    private readonly ConcurrentDictionary<int, Table> _undeleted = new();

    // One seat per member: claimed before the table is asked, so two calls at once cannot seat the same member twice.
    private readonly ConcurrentDictionary<ulong, int> _seatOf = new();
    private readonly ConcurrentDictionary<ulong, int> _watching = new();
    private readonly object _registry = new();
    private readonly SemaphoreSlim _listGate = new(1, 1);
    private int _nextId;
    private volatile bool _stopped;
    private bool _listDirty;

    public bool AllowAiSeats => options.Value.AllowAiSeats;

    public IReadOnlyList<TableSummary> List() => [.. _tables.Values.OrderBy(t => t.Id).Select(t => t.Summary)];

    /// <param name="stake">The big blind of one of the <see cref="TableKinds.Presets"/> of the game.</param>
    public async Task<TableResult> CreateAsync(ulong userId, string name, TableGameKind kind, long stake)
    {
        if (_stopped)
        {
            return new TableResult(TableStatus.Closed);
        }

        if (TableKinds.FindStakes(kind, stake) is not { } stakes)
        {
            return new TableResult(TableStatus.BadStakes);
        }

        if (!_seatOf.TryAdd(userId, -1))
        {
            return new TableResult(TableStatus.AlreadySeated);
        }

        Table table;
        lock (_registry)
        {
            if (_tables.Count >= TableRules.MaxTables)
            {
                _seatOf.TryRemove(new KeyValuePair<ulong, int>(userId, -1));
                return new TableResult(TableStatus.TooManyTables);
            }

            var id = ++_nextId;
            table = NewTable(id, kind, stakes);
            _tables[id] = table;
            _seatOf[userId] = id;
        }

        var result = await table.SitAsync(userId, name, 0);
        if (!result.Ok)
        {
            lock (_registry)
            {
                _tables.TryRemove(table.Id, out _);
            }

            _seatOf.TryRemove(new KeyValuePair<ulong, int>(userId, table.Id));
            return result;
        }

        await UnwatchAsync(userId);
        await PublishListAsync();
        return result;
    }

    private Table NewTable(int id, TableGameKind kind, TableStakes stakes) =>
        new(id, stakes, newGame(kind, stakes), ledger, saves, time, notifier, logging, user => _seatOf.TryRemove(new KeyValuePair<ulong, int>(user, id)));

    public async Task<TableResult> SitAsync(ulong userId, string name, int tableId, int? seat)
    {
        if (_stopped)
        {
            return new TableResult(TableStatus.Closed);
        }

        if (!_tables.TryGetValue(tableId, out var table))
        {
            return new TableResult(TableStatus.NoSuchTable);
        }

        if (!_seatOf.TryAdd(userId, tableId))
        {
            return new TableResult(TableStatus.AlreadySeated);
        }

        var result = await table.SitAsync(userId, name, seat);
        if (!result.Ok)
        {
            _seatOf.TryRemove(new KeyValuePair<ulong, int>(userId, tableId));
        }
        else
        {
            // A member follows one table at a time: sitting ends any watching, so another table's view stops coming.
            await UnwatchAsync(userId);
        }

        await AfterAsync(table);
        return result;
    }

    public async Task<TableResult> LeaveAsync(ulong userId)
    {
        if (_stopped)
        {
            return new TableResult(TableStatus.Closed);
        }

        if (SeatedTable(userId) is not { } table)
        {
            return new TableResult(TableStatus.NotSeated);
        }

        var result = await table.LeaveAsync(userId);
        await AfterAsync(table);
        return result;
    }

    /// <param name="game">The game the action belongs to: the same words mean other things at another game, so an action aimed at the wrong game's table is refused.</param>
    public async Task<TableResult> ActAsync(ulong userId, string kind, long amount = 0, TableGameKind game = TableGameKind.Poker)
    {
        if (_stopped)
        {
            return new TableResult(TableStatus.Closed);
        }

        if (SeatedTable(userId) is not { } table)
        {
            return new TableResult(TableStatus.NotSeated);
        }

        if (table.Kind != game)
        {
            return new TableResult(TableStatus.Refused, await table.ViewAsync(userId), TableRefusal.NotAllowed);
        }

        var result = await table.ActAsync(userId, new TableAction(kind, amount));
        await AfterAsync(table);
        return result;
    }

    public async Task<TableResult> AddAiAsync(ulong userId)
    {
        if (_stopped)
        {
            return new TableResult(TableStatus.Closed);
        }

        if (!AllowAiSeats)
        {
            return new TableResult(TableStatus.AiNotAllowed);
        }

        if (SeatedTable(userId) is not { } table)
        {
            return new TableResult(TableStatus.NotSeated);
        }

        var result = await table.AddAiAsync(userId);
        await AfterAsync(table);
        return result;
    }

    public async Task<TableResult> RemoveAiAsync(ulong userId)
    {
        if (_stopped)
        {
            return new TableResult(TableStatus.Closed);
        }

        if (!AllowAiSeats)
        {
            return new TableResult(TableStatus.AiNotAllowed);
        }

        if (SeatedTable(userId) is not { } table)
        {
            return new TableResult(TableStatus.NotSeated);
        }

        var result = await table.RemoveAiAsync(userId);
        await AfterAsync(table);
        return result;
    }

    /// <summary>The table the user sits at, as they see it, so a reload goes back to it; <c>null</c> when they sit nowhere.</summary>
    public async Task<TableView?> GetSeatedViewAsync(ulong userId) =>
        SeatedTable(userId) is { } table ? await table.ViewAsync(userId) : null;

    /// <summary>Follows a table with public information only. A member who sits somewhere can only follow that table.</summary>
    public async Task<TableResult> WatchAsync(ulong userId, int tableId)
    {
        if (_seatOf.TryGetValue(userId, out var seatedAt) && seatedAt != tableId)
        {
            return new TableResult(TableStatus.AlreadySeated);
        }

        if (!_tables.TryGetValue(tableId, out var table))
        {
            return new TableResult(TableStatus.NoSuchTable);
        }

        await UnwatchAsync(userId);
        var result = await table.WatchAsync(userId);
        if (result.Ok)
        {
            _watching[userId] = tableId;
        }

        return result;
    }

    public async Task UnwatchAsync(ulong userId)
    {
        if (_watching.TryRemove(userId, out var tableId) && _tables.TryGetValue(tableId, out var table))
        {
            await table.UnwatchAsync(userId);
        }
    }

    #region Presence

    /// <summary>Call when a user opens a connection; the first one brings a seat back from away.</summary>
    public async Task UserConnectedAsync(ulong userId)
    {
        if (presence.Connected(userId) && SeatedTable(userId) is { } table)
        {
            await table.SetAwayAsync(userId, false);
            await AfterAsync(table);
        }
    }

    /// <summary>Call when a connection closes; the last one marks the seat away, kept for <see cref="TableRules.Grace"/>.</summary>
    public async Task UserDisconnectedAsync(ulong userId)
    {
        if (!presence.Disconnected(userId))
        {
            return;
        }

        await UnwatchAsync(userId);
        if (SeatedTable(userId) is { } table)
        {
            await table.SetAwayAsync(userId, true);
            await AfterAsync(table);
        }
    }

    #endregion

    #region Time, stopping and restoring

    /// <summary>
    /// Keeps <paramref name="tableId"/> from being given to a new table. The start-up restore calls it for every saved table, the
    /// ones it cannot restore included, since a bet of theirs may still be in play under that id.
    /// </summary>
    internal void ReserveId(int tableId)
    {
        lock (_registry)
        {
            _nextId = Math.Max(_nextId, tableId);
        }
    }

    /// <summary>
    /// Puts a saved table back before the casino takes requests: it counts towards the table limit, its members hold their seats
    /// and their seats start away (see <see cref="Table.RestoreAsync"/>). A table that is over once its hand is paid closes
    /// instead. Throws, with no token moved, when the snapshot cannot be used.
    /// </summary>
    /// <param name="betsInPlay">Every bet in play, read at the start.</param>
    /// <returns>Whether the table is open again, and the bets in play it still needs, as (game key, user): the give-back of bets nobody holds leaves them.</returns>
    internal async Task<(bool Open, IReadOnlyList<(string Game, string UserId)> Held)> RestoreAsync(TableSnapshot saved, DateTimeOffset savedAt, IReadOnlyList<Stake> betsInPlay)
    {
        ReserveId(saved.Id);
        if (_tables.ContainsKey(saved.Id))
        {
            throw new InvalidOperationException($"Table {saved.Id} is already open");
        }

        foreach (var member in saved.Seats.Select(s => s.UserId).OfType<ulong>())
        {
            if (_seatOf.TryGetValue(member, out var other))
            {
                throw new InvalidOperationException($"User {member} already sits at table {other}");
            }
        }

        var table = NewTable(saved.Id, saved.Kind, saved.Stakes);
        var restored = await table.RestoreAsync(saved, savedAt, betsInPlay);
        if (table.Closed)
        {
            return (false, []);
        }

        lock (_registry)
        {
            _tables[saved.Id] = table;
            foreach (var member in restored.Members)
            {
                _seatOf[member] = saved.Id;
            }

            _listDirty = true;
        }

        return (true, restored.Held);
    }

    /// <summary>Moves every table's clocks. Called every second by <see cref="TablesSweeper"/>.</summary>
    public async Task TickAsync()
    {
        var open = settings.Casino.Enabled && !_stopped;
        foreach (var table in _undeleted.Values.OrderBy(t => t.Id))
        {
            await table.RetryDeleteAsync();
            if (!table.RowDeletePending)
            {
                _undeleted.TryRemove(table.Id, out _);
            }
        }

        foreach (var table in _tables.Values.OrderBy(t => t.Id))
        {
            try
            {
                await table.TickAsync(open);
            }
            catch (Exception ex)
            {
                await logging.LogChannelAndFile($"{TableKinds.LogPrefix(table.Kind)}: ERROR on the tick of table {table.Id}: {ex}", ExtendedLogSeverity.Error);
            }

            await AfterAsync(table);
        }
    }

    /// <summary>
    /// Refuses every further change, lets the ones under way finish and saves each table once more. Nothing is given back and no
    /// table closes: the hands and the bets in play are what the next start restores. Called once, when the server stops.
    /// </summary>
    public async Task StopAsync()
    {
        _stopped = true;
        foreach (var table in _tables.Values.OrderBy(t => t.Id))
        {
            try
            {
                await table.StopAsync();
            }
            catch (Exception ex)
            {
                await logging.LogChannelAndFile($"{TableKinds.LogPrefix(table.Kind)}: ERROR stopping table {table.Id}: {ex}", ExtendedLogSeverity.Error);
            }
        }

        foreach (var table in _undeleted.Values.OrderBy(t => t.Id))
        {
            await table.RetryDeleteAsync();
        }
    }

    #endregion

    private Table? SeatedTable(ulong userId) =>
        _seatOf.TryGetValue(userId, out var id) && _tables.TryGetValue(id, out var table) ? table : null;

    /// <summary>Drops a closed table from the registry, then tells the lobby if anything in it changed.</summary>
    private async Task AfterAsync(Table table)
    {
        if (table.Closed)
        {
            bool removed;
            lock (_registry)
            {
                removed = _tables.TryRemove(table.Id, out _);
            }

            if (removed)
            {
                if (table.RowDeletePending)
                {
                    _undeleted[table.Id] = table;
                }

                foreach (var (user, watched) in _watching)
                {
                    if (watched == table.Id)
                    {
                        _watching.TryRemove(new KeyValuePair<ulong, int>(user, watched));
                    }
                }

                _listDirty = true;
            }
        }

        await PublishListAsync();
    }

    private async Task PublishListAsync()
    {
        await _listGate.WaitAsync();
        try
        {
            var tables = _tables.Values.OrderBy(t => t.Id).ToList();
            if (!_listDirty && tables.All(t => t.Summary == t.PublishedSummary))
            {
                return;
            }

            _listDirty = false;
            foreach (var table in tables)
            {
                table.PublishedSummary = table.Summary;
            }

            try
            {
                await notifier.TablesChangedAsync([.. tables.Select(t => t.Summary)]);
            }
            catch (Exception ex)
            {
                await logging.LogChannelAndFile($"WebTables: ERROR pushing the tables list: {ex.Message}", ExtendedLogSeverity.Error);
            }
        }
        finally
        {
            _listGate.Release();
        }
    }
}
