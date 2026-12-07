# #418 Web casino: restart safely, losing no game in progress

Status: approved (the two new tables included); #418.1 and #418.2 committed; #418.3 next.

## Goal

The web casino can restart at any moment, for a deploy or after a crash, and players carry on where they were once their page reconnects: poker tables keep their seats and the hand being played, an open blackjack hand and a slots hold offer are still there, and no token is lost or needs an admin to credit it back.

## Acceptance criteria

- AC1 WHEN the casino takes tokens for a game (a poker blind, bet, call or raise, a blackjack bet or double down, a slots bet), THE SYSTEM SHALL record them as a bet in play, keyed by the hand (`poker:<table>:<hand>`, `blackjack:<handId>`, `slots:<user>`), in the same database transaction as the balance change; a refused debit leaves no record. Settling a player (credit and history row) and giving back delete their record in the same transaction, and pay nothing when it is already gone. Check: store tests against PostgreSQL (Testcontainers).
- AC2 WHEN the casino starts and finds bets in play that no restored game holds, THE SYSTEM SHALL give them back to the balance and log each with user, game and amount. Check: unit tests.
- AC3 WHEN the casino restarts (graceful stop or crash) during a poker hand, THE SYSTEM SHALL reopen every table with the same id, stakes, seats (players who left mid-hand included), AI seats, hand number, button, board, pots, hole cards, player to act and tokens committed, and the hand continues by the same rules. Restored tables keep their members seated there (no second seat elsewhere), count towards the 20-table limit, and a new table never reuses their ids. Restarting twice in a row gives the same result. Check: unit tests restarting at each street and at showdown over one store; a hub test with two `CasinoWebFactory` instances sharing one store.
- AC4 WHEN a table is restored, THE SYSTEM SHALL wait for its players: every seated human starts away with the 60 s grace counted from the restore; the turn in progress gets a fresh 30 s turn when its player reconnects, or folds them when their grace ends; the next hand is dealt 5 s after the restore, only to players already back. Tables are restored however long ago they were saved. Check: unit tests with `FakeTimeProvider`.
- AC5 WHEN a crash falls between a money step and the save of the game, THE SYSTEM SHALL restore consistently: tokens taken for an action the saved hand does not hold are given back; WHEN a human's bet in play is missing or below what the saved running hand says they committed, the money has moved on without the game, so that hand is cancelled and its remaining bets are given back; a saved finished hand settles only the players whose bets are still in play. No player is ever paid twice. Check: unit tests with a store that fails on demand at each step.
- AC6 WHEN a hand ends, THE SYSTEM SHALL save it as finished before paying anyone; WHEN that save fails, no one is paid and the next tick retries. Check: unit test.
- AC7 WHEN a running hand's last save is more than 10 minutes old at the restore (a long outage, a rollback), THE SYSTEM SHALL cancel it and give its bets back; the table itself is restored. Check: unit test.
- AC8 WHEN the casino stops gracefully, THE SYSTEM SHALL refuse new changes, finish the ones under way, save every game and keep the bets in play; it no longer closes tables or gives back tokens. Check: unit test of the stop.
- AC9 WHEN the casino restarts during a blackjack hand, THE SYSTEM SHALL restore it with the same hand id, cards, dealer card, remaining deck and bet, so the next action plays on, and its idle timeout counts from the restore; a hand whose bet in play is gone is dropped. A blackjack on the deal is saved before it is paid. Check: unit tests.
- AC10 WHEN the casino restarts while a web slots hold offer is open, THE SYSTEM SHALL restore it with its held reels and expiry, still usable once: spending it deletes the saved offer before the respin is paid, so a crash costs at most the free respin, never a second one. New offer ids never repeat a restored one. Check: unit tests.
- AC11 A saved game is encrypted with the casino's Data Protection keys, so the database (Adminer, a backup) shows no card of a running game; the bets-in-play table holds only game, user and amount. A saved game that cannot be read or replayed is dropped and its bets given back, game by game, so one bad save cannot stop the casino from starting. Check: unit tests (no card text in the stored bytes; a save under other keys; a corrupt save).
- AC12 WHEN the database cannot be read at start, THE SYSTEM SHALL fail to start rather than run without its saved games. Check: unit test of the restorer.
- AC13 WHEN a page's connection comes back after a restart, THE SYSTEM SHALL show the table again: the seated player through the existing push when their seat comes back, a watcher by the client sending `TableWatch` again. Blackjack and slots pages need no change (same hand and offer ids). Check: client tests (Vitest); hub test of a re-watch after a restart.
- AC14 The Discord bot behaves as before: the seams added to `Blackjack` and `SlotsService` default to today's behavior, and its slots hold offers stay in memory. `dotnet test`, client lint, test and build pass. Check: commands.

## Design

### Options compared (#418)

| Idea | Verdict |
| --- | --- |
| Keep game state in the database and restore it | **Chosen.** The only one that meets the goal for deploys and crashes alike. |
| Record bets in play in the database | Chosen as its first step (#418.1): alone it ends token loss on a crash, and it is the money record the restore checks against. |
| Drain before stopping | Rejected. Tables still close; the casino is unreachable for the whole drain (`Recreate` starts the new pod only once the old one is gone, and a stopping pod gets no new connections, so a player whose socket drops cannot come back); no help on a crash. |
| Warn players | Rejected. Softens the loss, does not prevent it; needs the deploy to signal ahead. |
| Wait for a quiet moment | Rejected. A table with players seated all evening is never quiet, so a time limit ends in the same loss; it holds back fixes and adds a gate to the deploy pipeline. |
| Redeploy less often | Rejected. No help on a crash, and the image ships the whole `DiscordBot.dll`, so a path filter guessing which bot files matter would one day run stale code. Seven casino deploys in the month to 2026-12-07. |

### Storage

- The casino creates its own two tables at start (`CREATE TABLE IF NOT EXISTS`), since the bot never reads them: `casino_web_stakes` (`Game text`, `UserId text`, `Amount bigint`, `UpdatedAt timestamptz`, primary key `(Game, UserId)`) and `casino_web_games` (`Game text PRIMARY KEY`, `State bytea`, `UpdatedAt timestamptz`). Unquoted identifiers, signed types (D2). Additive: no existing table changes, the `pg_dump` backup includes them. D9 in `docs/decisions.md` records this, the options above, and why a debit may write a second table in one statement without breaking D4.
- **`IWebCasinoStore`** (`CasinoWeb/Data/`): Npgsql transactions over the connection string; `FakeWebCasinoStore` for unit and hub tests (`CasinoWebFactory` registers it). Debit = a data-modifying CTE (debit only when the balance covers it, as `TryDebitTokens`) + stake upsert; settle = credit + the same `Game` history row `CasinoService.UpdateUserTokens` writes (reusing `ICasinoRepo.InsertTransaction`'s SQL and serialization in the transaction if Insight.Database allows it, else one shared definition, never a copy) + stake delete, all only when the stake row exists; give-back (whole or partial) likewise. `TableLedger`, `WebBlackjackService` and a web `ISlotsLedger` use it; the `WebPoker` / `WebBlackjack` log lines stay. `CasinoWeb.Tests` gains `Testcontainers.PostgreSql` (test only, the version `DiscordBot.Tests` uses).
- **Order of writes.** Taking tokens: money, then save. Paying a hand: save it as finished, then pay each player (AC6). Spending a hold offer: delete the saved offer, then pay. Each money step is idempotent through its stake row, so a replayed settlement never pays twice.
- **Saves.** After every change, inside the game's existing gate, the whole game is serialized to JSON with a format version, protected with `IDataProtector` (purpose `casino-games`) and upserted; a game that ends deletes its row. A failed save is logged and the next change rewrites the whole game (except AC6, which blocks payment).
  - Poker: `Table.Snapshot()` / restore through a `TableService.RestoreAsync` entry point that sets the id counter, fills the seat map and the table registry. The snapshot holds the table (id, stakes, seats with user, name, AI flag, missed turns, stand-up flag, hand number, AI count, button) and the running hand: participants (seat, user, reserved) including those who left, its setup (seats and stakes, button, blinds, deck order) and a journal of the accepted `Act` / `Forfeit` / `CapStake` calls, kept by `PokerTableGame` (refused calls are not journaled). `HoldemHand` is pure, so restoring replays the journal on a new hand: the engine is unchanged, and an engine rule change that makes a replay fail is "cannot replay" (AC11).
  - Blackjack: hand id, bet, doubled flag, deck order as dealt, the player's actions; `Blackjack` gains a seam to deal from a given deck order, default unchanged (bot code). Saved right after the deal, before a blackjack on the deal is paid.
  - Slots: `SlotsService` gains an `ISlotsHoldStore` seam (in-memory default for the bot); `ToggleHold` becomes async so the casino's store saves each toggle. The offer counter starts above the highest restored id.

### Restore and stop

- `GameRestorer`, a hosted service registered before the sweepers, restores in `StartAsync`, which ASP.NET Core completes before the server accepts requests: load each saved game, decrypt, replay, check it against its bets in play (AC5, AC7), then give back the bets no game holds (AC2).
- Stop: `TableService`, `WebBlackjackService` and the web slots refuse new changes once stopping (they already have a stopped flag or in-flight guard), each gate drains, the sweepers stop, nothing is given back. Refusals reuse today's failure answers. `terminationGracePeriodSeconds` and the k8s and `docs/deployment.md` comments are updated.

### Limits

- A restart still pauses play for the time the pod takes to come back.
- One replica stays: games live in memory while the casino runs; the database is their copy.
- A slots jackpot share claimed just before a crash is still lost (`SlotsService` claims it before paying); the window is a few milliseconds on about one spin in 8,400. Documented in `docs/casino.md` Known limits.
- Rolling back to an image older than this plan: it ignores the saved games (their bets stay held) and gives back only its own; the next newer start restores the tables, cancels hands older than 10 minutes (AC7) and gives back what moved on (AC5).
- Not in this plan: the Discord bot's games and its hold offers (#347 for its bets), several replicas, a restart warning, deploy path filters.

## Checklist

### #418.1 Bets in play in the database

- [x] Table bootstrap (both tables), `IWebCasinoStore` with its fake, `TableLedger`, `WebBlackjackService` and the web `ISlotsLedger` through it (AC1). Graceful stop still gives back and closes, as today.
- [x] At start, every bet in play is given back and logged, and every saved game deleted (none is restored yet) (AC2).
- [x] Testcontainers store tests; unit test of the start-up give-back.
- [x] `docs/casino.md` (A stop or crash), `CasinoWeb/README.md` and `docs/deployment.md` (a crash no longer needs an admin credit), `AGENTS.md` (the casino's own tables), D9.

Visible after: nothing in play; after a crash, the tokens of interrupted games come back by themselves at the next start.
Needs you: nothing.

Decided during the run: each money move is a Npgsql transaction that calls `ICasinoRepo`'s own statements (`TryDebitTokens`, `AdjustTokens`, `InsertTransaction`) through Insight's `OpenWithTransactionAsync` + `As<ICasinoRepo>()`, with the stake row locked before the balance row, instead of one data-modifying CTE per move. Why: it reuses the bot's SQL with no copy, as the plan prefers, and each balance change stays a single relative statement (D4). Alternative: a CTE debit with its own `UPDATE ... RETURNING`. To change: rewrite `PostgresWebCasinoStore.TryDebitAsync`; the interface and the tests stay.
Decided during the run: `TokenTransaction.Create` (bot `Domain/Casino/CasinoUser.cs`) builds the history row, and `CasinoService.RecordTransaction` calls it, so the casino's settle writes the row through the same constructor with no behavior change for the bot. Alternative: a second copy of the five fields in the store. To change: inline it back.
Decided during the run: a free slots respin win is paid by `IWebCasinoStore.CreditAsync` (credit and `Game` row, no bet in play), since the respin has no stake; `WebSlotsLedger.Settle` picks it from `SlotsService.RespinDetail`, a public constant the bot's `SlotsService` also uses (no behavior change). A settle whose bet is gone throws `InvalidOperationException`, so `SlotsService` runs its normal failure path (give back, which also pays nothing). Alternative: a `respin` flag on `ISlotsLedger` (bot code). To change: add the flag when #418.4 reworks the slots seam.
Decided during the run: a give-back never returns more than the bet holds (a request above it returns the bet), and `TableLedger` / `WebBlackjackService` take the table and hand numbers (not a preformatted `where` text) so the ledger builds the key; log lines keep their text. A failed settlement keeps the bet in play, so the next start gives the bet back (the winnings above it are logged as owed, as before), except a failed winning slots spin: `WebSlotsLedger` takes its bet out of play with `IWebCasinoStore.DiscardAsync` (no payment), because `SlotsService` logs that the bet was already taken and the payout is owed; if the discard also fails the log says to credit only payout minus bet. Alternative: leave the bet and word the slots log differently (bot code).
Decided during the run: a bet left in play (a failed settlement or give-back, a start-up give-back that failed) can meet a later game with the same key (`slots:<user>`, a table id reused after a restart, a retried hand number). `IWebCasinoStore.SettleAsync` therefore takes `staked`, what the game itself took, and gives back any surplus in the bet row in the same transaction, with no history row (as a give-back writes none), returning it as `Settlement.LeftInPlay` for the caller to log. Alternative: key the bet with a unique id per game. To change: key by id when #418.2 hand-keys the stakes.
Decided during the run: `PostgresWebCasinoStore` keeps inline SQL for the casino's own two tables and reuses `ICasinoRepo` bound to the transaction for balances and history (noted in D9). Alternative: an `IWebCasinoRepo` Insight interface. To change: move the statements into one and bind it with `As<>()` on the same transaction.
Decided during the run: the start-up step is the hosted service `StartupRecovery` (`CasinoWeb/Data/`), registered first in `AddCasinoHub`. #418.3 adds the restore to it or replaces it with `GameRestorer`. A bet that cannot be given back at start is logged as an error and left in play for the next start; only an unreadable database stops the start.

### #418.2 Poker saves

- [x] `PokerTableGame` journal, `Table.Snapshot()`, the protected save after every change and the finished-hand save before payment (AC6), hand-keyed stakes; unit tests of the snapshot content and of AC6.

Visible after: nothing: tables are saved but not yet restored.
Needs you: nothing.

Decided during the run: the saved-game store is three more members of `IWebCasinoStore` (`SaveGameAsync`, `DeleteGameAsync`, `GetGamesAsync`; `SavedGame` = key, protected bytes, `UpdatedAt`) rather than a second interface, and the caller passes `UpdatedAt` from its own `TimeProvider`, so #418.3's 10-minute check (AC7) runs on the test clock. Alternative: a separate `IGameStore`, or the database's `now()`. To change: move the three members to their own interface and register it next to the store.
Decided during the run: `GameSaves` (`CasinoWeb/Data/`) is generic (`SaveAsync<T>`, `Read<T>`, `DeleteAsync`), so #418.4's blackjack and slots saves reuse it. It writes `{Version, State}` as JSON, protected with `IDataProtector` purpose `casino-games`; `Read` throws `SavedGameException` for other keys, corrupt bytes or an unknown version, which #418.3 turns into "drop the game, give its bets back" (AC11). Alternative: a poker-only saver. To change: inline it in `Table`.
Decided during the run: the snapshot is `TableSnapshot` (`Tables/TableSnapshot.cs`) with a polymorphic `GameSnapshot` from `ITableGame.Snapshot()` (a new interface member); the poker one holds the button, the previous button and a `PokerHandRecord` (seats and stakes, button, blinds, the whole deck, the journal of `PokerMove`s), whose `Replay()` rebuilds the `HoldemHand` and throws when a journaled move is refused: #418.3 calls it, and `PokerTableGameJournalTests` proves it matches the live hand at each street and at showdown. `CapStake` is journaled only when it lowers a stake of a running hand. The finished hand stays in the snapshot until the next deal (`Finished`, `Settled`). Alternative: serialize `HoldemHand`'s state directly (then an engine change breaks saves silently). To change: replace `PokerHandRecord`.
Decided during the run: `Table` saves in `SaveAndPushAsync` (every change except an away flip or a watch, which the snapshot does not hold) and deletes the row once closed, including on a graceful stop. A hand finished while the store fails is not paid: `SettleAsync` saves first, the tick retries (`IsUnsettled`), no new hand is dealt, and the table stays open even when its last human left, until the payment goes through. A failed save is logged once (`WebPoker: ERROR saving table N`) and once more when saving works again, not every second, so an outage does not flood the log channel. A graceful stop with such an unpaid finished hand still gives nothing back (the bets stay in play for the next start's give-back); #418.3 reworks the stop. Alternative: log every failure. To change: drop the `_saveFailing` flag in `Table.PersistAsync`.
Decided during the run: after review, a closed table whose row delete failed is kept by `TableService` (`_undeleted`) and `Table.RetryDeleteAsync` runs on each tick until it works (the delete is idempotent; table ids are never reused, so a retry cannot hit a newer table). Alternative: leave the stale row for the next start's `DeleteAllGamesAsync` (not true once #418.3 restores from it). To change: drop `_undeleted`.
Decided during the run: while a finished hand is unsettled, a tick makes exactly one save attempt (inside `SettleAsync`) and pushes only when a seat stood up that tick; `StopAsync` with such a hand logs per human participant what is owed, what stays in play (the bet, which the next start gives back) and the amount to credit above it, `max(0, owed - staked)`, then closes. Alternative: give back at stop what the hand would pay (needs the save to work). To change: `Table.LogOwedAsync`.
Decided during the run: hand-keyed stakes (`poker:<table>:<hand>`) were already done in #418.1, so this item adds none.

### #418.3 Poker tables survive a restart

- [ ] `GameRestorer`, `TableService.RestoreAsync`, reconciliation, clocks, the new stop (AC3 to AC5, AC7, AC8, AC11, AC12); the start-up give-back now skips restored hands.
- [ ] Client re-watch on reconnect (AC13).
- [ ] Unit, hub and client tests as in the criteria; `docs/casino.md`, `CasinoWeb/README.md`, k8s comments.

Visible after: a deploy no longer closes poker tables; the hand continues once the page reconnects.
Needs you: nothing.

### #418.4 Blackjack hands and slots hold offers survive

- [ ] `Blackjack` deck seam and `ISlotsHoldStore` (bot code, defaults unchanged); web saves and restore (AC9, AC10, AC14).
- [ ] Unit tests; `docs/casino.md`, `CasinoWeb/README.md`.

Visible after: an open blackjack hand and a hold offer are still there after a restart.
Needs you: run Deploy to Dev, then with two accounts sit at a table and start a hand, open a blackjack hand and get a hold offer; restart the dev casino pod mid-hand and check each carries on and the balances match (at the end).
