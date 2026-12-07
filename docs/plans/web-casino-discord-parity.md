# #417 Web casino: everything the Discord casino does

Status: finished, waiting for the user's review.

## Goal

A member never has to go back to Discord for a casino feature: the web casino also gifts tokens, shows the token history, personal statistics, the token and game leaderboards, the rules and paytable of each game, and seats members at shared Blackjack and Rock Paper Scissors tables, on the same balance and the same records as the Discord casino.

## Acceptance criteria

- AC1 WHILE the bot runs, THE SYSTEM SHALL keep, on every casino account, the member's current display name, empty once they left the guild: at the bot's start, on a casino member's join, leave or rename, and in a full pass every 10 minutes that also picks up new accounts and heals missed events. A name is emptied only when the guild is available with its full member list. Check: unit tests of the sync over a fake member source; manual: rename yourself, see the new name on the web leaderboard.
- AC2 WHEN a member types 2 to 32 characters in the gift recipient field, THE SYSTEM SHALL list up to 10 members whose name contains the text (case ignored, `%` and `_` taken literally), only casino accounts with a name (so members still in the guild), never the member themselves, names starting with the text first, then alphabetical, 250 ms after typing stops. An account the bot has not named yet is not listed. Check: unit tests of the search; client tests.
- AC3 WHEN a member gifts an amount, THE SYSTEM SHALL move it with the same `CasinoService.TransferTokens` as `/casino tokens gift` (same `Gift` rows on both sides, same log line), and refuse with the reason a zero or negative amount, a balance that does not cover it, themselves, and a recipient not listed by AC2. Check: hub tests over `FakeCasinoRepo`.
- AC4 WHEN a gift reaches a recipient who has the web casino open, THE SYSTEM SHALL update their header balance and show `<name> gifted you N tokens`. Check: hub test with two clients.
- AC5 WHEN a member opens History, THE SYSTEM SHALL list their transactions newest first, 20 at a time with `Show more`, never repeating or skipping a row when new ones arrive meanwhile, each with the title, amount and wording of `/casino tokens history`; a partner or admin with no name (no casino account, or no longer in the guild) gets Discord's fallback title (`Gift Received`, `Gift Sent`, no admin name). Check: unit tests of the formatter shared with the bot; hub test of the paging with rows added between pages.
- AC6 WHEN a member opens Statistics, THE SYSTEM SHALL show per game the same wins, losses, win rate, net and average profit as `/casino statistics`, Slots and Texas Hold'em included. Check: unit test comparing both paths on the same rows.
- AC7 WHEN a member opens Leaderboards, THE SYSTEM SHALL show the top 15 balances and the top 9 game scores with the ranking and fields of `/casino tokens leaderboard` and `/casino leaderboard`, the member's own row added when outside the top, ties in balance broken by account in both Discord and the web, and a game filter: All, Slots, Blackjack, Texas Hold'em, Rock Paper Scissors, Poker (five-card draw). Any other filter is refused. `/casino leaderboard` in Discord gains Slots and Texas Hold'em. Check: unit tests; manual in Discord.
- AC8 WHEN a member opens `Rules` in a game, THE SYSTEM SHALL show that web game's rules: Slots the bet range, paytable, jackpot share and current jackpot, hold and respin; Blackjack the payouts (win 2× the bet, tie the bet back, natural 1:1), double down, dealer hits soft 17; each table game its bets, seats, turn order, 30 s turn, what a timeout and a leave do. Check: client tests naming these lines.
- AC9 WHEN a member opens Blackjack tables or Rock Paper Scissors in the lobby, THE SYSTEM SHALL list that game's tables and create, watch, sit and leave them as the Poker tables list does (same list, live updates, one seat per member across all games, 20 tables for all games together). Check: hub tests; manual side by side with Poker.
- AC10 WHEN at least one seated player at a Blackjack table is back and can cover its bet and no hand runs, THE SYSTEM SHALL, 5 s after the previous hand, take the bet from each such player, deal, and let players act as Discord's Blackjack does (one action per player per round, in seat order; hit, stand, double down), 30 s per turn, then play the dealer; each player is credited as in solo web Blackjack (win 2× the bet, tie the bet, loss 0; a double down takes a second bet first and is refused when the balance cannot cover it) with one `Game` transaction, `game=Blackjack`. A timeout or a leave stands the hand, which settles normally. Check: unit tests with a fake clock and fixed decks.
- AC11 WHEN both seated players of a Rock Paper Scissors table are back and can cover its bet and no hand runs, THE SYSTEM SHALL take the bet from both, let each choose in turn (the first chooser alternates each hand), 30 s per turn, and credit the winner both bets; a tie gives each bet back; a timeout or a leave loses the hand. One `Game` transaction each, `game=Rock Paper Scissors`. Check: unit tests.
- AC12 WHILE a hand runs, THE SYSTEM SHALL never send the dealer's face-down card before the dealer plays, nor a Rock Paper Scissors choice before both chose, to anyone (players and watchers), nor write them to a log. Check: hub tests asserting the received payloads.
- AC13 WHEN the casino restarts during a Blackjack or Rock Paper Scissors table hand, THE SYSTEM SHALL restore the table and its hand as poker tables are restored (same reconciliation with bets in play, same give-back of what no restored game holds). Check: restore unit tests per game.
- AC14 Poker tables, slots, solo blackjack and the daily reward behave as before; poker tables and bets in play saved by the current image restore unchanged. Check: existing tests; a restore test from a poker save in the current format.
- AC15 WHEN the bot has not added the name column yet (the casino deployed first), THE SYSTEM SHALL show the pages with fallback names and an empty recipient search, logging one warning. Check: unit test with a missing column.
- AC16 `dotnet test`, client lint, test and build pass. Check: commands.

## Design

- **Member names (bot).** The web casino has no bot token, so it cannot name anyone but the logged-in member. The bot, which downloads every member (`AlwaysDownloadUsers`), writes the names where the casino reads balances: one new column `DisplayName text NULL` on `casino_users` (`CasinoUser.DisplayName`), added by `DatabaseService` at every start with `ALTER TABLE casino_users ADD COLUMN IF NOT EXISTS DisplayName text`, run like `JackpotProps.EnsureStatements` (independently of the casino tables' creation); existing rows keep every value and get a name on the first pass. `NULL` means unknown or no longer in the guild, which is exactly when Discord shows its fallback. `CasinoMemberSyncService` (resolved in `Ready`) reads members through a small `ICasinoMemberSource` (the guild in production, a fake in tests): a full pass over `casino_users` at start and every 10 minutes, and one row on `UserJoined`, `UserLeft`, `GuildMemberUpdated` for casino users. A name is set to `NULL` for a missing member only when the guild is available and `HasAllMembers`. `ResetAllCasinoData` deletes the names with the accounts. The bot is the only writer of the column (an account the web creates gets its name at the next pass); the casino only reads it and, when the column is missing, treats every name as unknown (AC15). It does not add the column: the bot owns the schema.
- **Shared formatting (bot).** `TransactionFormatter` takes a name lookup (`Func<string, string?>`, `null` when not in the guild) instead of a `SocketGuild`; the Discord path passes `guild.GetUser(id)?.DisplayName`, output unchanged. Rules text is not shared: the Discord embeds describe Discord's flow; the web writes its own.
- **Queries (bot).** `ICasinoRepo` gains: one user's transactions before a given id (`WHERE Id < @before ORDER BY Id DESC LIMIT 20`, keyset, so new rows never shift a page), one user's `Game` rows, setting a name, and the name reads (search, names by ids). `GetGameStatistics` gets a `string userId` overload on the per-user query (the `IUser` one calls it, so Discord stops loading every player's rows). `GetTopTokenHolders` orders by `Tokens DESC, UserID`. Discord's filter uses a new choice enum `LeaderboardGame` with the five names, apart from `CasinoGame`, which also creates games.
- **Leaderboard cache (casino).** Per filter, the casino computes the full sorted list once (`GetLeaderboard(int.MaxValue)`, `GetGameLeaderboard(game, int.MaxValue, null)`), keeps it 60 s with one computation in flight, and cuts the top and the caller's row from it per request. The filter is checked against the allow-list before anything runs.
- **Hub.** `MembersSearch(text)`, `GiftTokens(recipientId: string, amount)`, `History(beforeId?)`, `Statistics()`, `TokenLeaderboard()`, `GameLeaderboard(game?)`, all `[GameAction]` (5 per second, membership recheck, refused while the casino is closed, as the lobby is then not shown). Ids travel as strings (Discord ids exceed JavaScript's safe integers). Push `BalanceChanged(balance, giftFrom?)` to the recipient's connections (`Clients.User`). Web gifts have no cap or cooldown, as in Discord, and are not posted in Discord (`docs/decisions.md` D5 keeps big wins the only post).
- **Client screens.** The lobby gets a second list, `Tokens`: History, Statistics, Leaderboards, Gift. Each opens a screen with a back button, like the games, plain and functional (the prototype-first rule of #410; the visual design comes with #413). Gift is a form: recipient search, amount, `Send`; success returns to the lobby with a toast. Rules are a collapsed `Rules` section under each game (`<details>`), not a dialog.
- **Tables for several games.** `TableService` holds tables of several kinds (`TableGameKind`: Poker, Blackjack, RockPaperScissors), built by a factory per kind. `ITableGame` gains `MinPlayers` (Table's hard-coded 2 becomes it: poker 2, Blackjack 1, Rock Paper Scissors 2). Each kind has its presets: poker its blinds; Blackjack and Rock Paper Scissors one bet per hand, 10, 50 or 250, stored as `TableStakes(0, bet)` so the saved format stays. `TableSnapshot` gains `Kind`, read as Poker when absent. `TableRules` keeps the shared timers and limits (20 tables in all, 30 s turn, 60 s grace, 2 missed turns, 5 s between hands); seats and the balance to sit move to each game (poker 6 seats and 10 big blinds, Blackjack 6 seats and one bet, Rock Paper Scissors 2 seats and one bet). Keys stay per kind so no saved row changes: poker `poker:<table>` and `poker:<table>:<hand>`, Blackjack `bjtable:…`, Rock Paper Scissors `rps:…`; the hard-coded poker keys and log prefix in `Table` (`StakeKeys.Poker`, `GameKeys.Poker`) and `TableLedger` come from the kind, and `GameRestorer` parses the three prefixes, reserves the ids and builds the game from the kind. Log prefixes: `WebPoker`, `WebBlackjackTable`, `WebRps`.
- **Hub for tables.** `TableCreate(kind, stake)` replaces `TableCreate(bigBlind)`; `TablesList` and `TablesChanged` carry the kind; `GetState`'s `PokerInfo` becomes `TablesInfo` with the presets per kind. Actions: `PokerAct` stays, plus `BlackjackTableAct(action)` and `RpsChoose(choice)`. A tab still running the old client after a deploy gets a refused call until reloaded, as any client change today.
- **Blackjack tables.** `BlackjackTableGame : ITableGame` over the bot's `Blackjack`, unchanged: several players, turn order from its `CurrentPlayer`, the dealer hitting soft 17, a natural paying 1:1 and beating a dealer natural, as in Discord. The table game shuffles a deck of 52 × players with `RandomNumberGenerator` and passes it to `new Blackjack(deck)`. Deal costs each player the bet; `MaxStake` is twice the bet; `LimitStake` changes nothing (the bet is taken at the deal; only a double down needs more, and it is priced and refused like any action); `Forfeit` and `TimeoutAction` stand; `Winnings` is bet plus payout with a doubled bet counted. Saved as the deck order and the journal of actions, as `BlackjackSave` does for a solo hand. AI seats (dev only) hit below 17.
- **Rock Paper Scissors tables.** `RpsTableGame : ITableGame` with its own pure rules in `CasinoWeb/Games/` (the bot's `RockPaperScissors` pays by pot share with free bets); sequential turns, so the table system needs no simultaneous turns, and the view hides the first choice until both chose. `Forfeit` and `TimeoutAction` lose the hand; `LimitStake` changes nothing; `MaxStake` is the bet. Saved as the first chooser and the choices. AI seats (dev only) choose at random.
- **Client tables.** `src/views/tables.ts` takes the kind. `src/games/blackjackTable/`: controller, Phaser scene reusing `src/games/cards/`, page; `src/games/rps/`: controller and a DOM page (three choice buttons, both hands in words and symbols), no Phaser. A reload resumes the seated table of any kind.
- **Failure modes.** A gift whose transfer fails changes nothing and says so. While the bot is down, names and the guild status stop updating and new accounts cannot be found as recipients; history, statistics and leaderboards still work. A member who left within the last 10 minutes, if `UserLeft` was missed, can still receive a gift.
- **Not in this plan:** Discord's five-card draw on the web (the web has Texas Hold'em); Discord posts of web gifts; avatars outside the header; chat (never); the 2D room (#413).
- **On finishing:** `docs/decisions.md` D9 gains the `bjtable:` and `rps:` keys, and a new decision records that the bot writes the member names the casino shows.

## Checklist

### #417.1 Member names

- [x] `casino_users.DisplayName` column, `ICasinoMemberSource`, `CasinoMemberSyncService` resolved in `Ready`, `ICasinoRepo` name writes and reads; unit tests (AC1).
- [x] `docs/casino.md`: the name column and why the bot writes it.

Decided during the run: `CasinoMemberSyncService` is resolved in `Ready` whatever `Casino.Enabled` says, because the web casino reads the names even when the bot's own casino commands are off; the alternative is resolving it only under `if (_settings.Casino.Enabled)` like the slots warm-up; change it in `Program.cs`.
Decided during the run: a failed row write is logged to the console and file only, and so is the first failed pass (it can be the first pass racing the column's creation at start); the second failed pass in a row is also posted once to the log channel, and the count resets on a success, because a database that stays down must reach the moderators without a warning every 10 minutes; the alternative is console and file only; change it in `CasinoMemberSyncService.SyncAll`.
Visible after: nothing: names are read from #417.2 on.
Needs you: nothing.

### #417.2 Gift and history

Depends on: #417.1.

- [x] Bot: `TransactionFormatter` name lookup, keyset history query; tests.
- [x] Casino: name reader with the missing-column fallback, `MembersSearch`, `GiftTokens`, `History`, `BalanceChanged`; hub tests (AC2–AC5, AC15); `CasinoWeb/README.md`.
- [x] Client: lobby `Tokens` list, Gift and History screens, header balance and toast on `BalanceChanged`; vitest; screenshots at 1280 × 720 and 390 px.

Decided during the run: `BalanceChanged` carries `{balance, gift: {from, amount}}` instead of `(balance, giftFrom?)`, because the notice `<name> gifted you N tokens` needs N, and the recipient's header adds the gift to the balance it shows instead of taking `balance` (the same rule as the daily claim, so a spin still being animated is not revealed early); the alternative is the plan's two arguments with the client working N out from the balance difference; change it in `TokenHubModels.cs` and `app.ts`.
Decided during the run: the history query takes the page size (`GetUserTransactionsBefore(userId, beforeId, limit)`) and the casino asks for 21 rows to know whether `Show more` is needed, instead of a fixed `LIMIT 20`; the alternative is a fixed 20 and a `Show more` that may open an empty page; change it in `TokenHistoryService`.
Decided during the run: the gift's log line and the recipient's notice name the sender by the name the bot stored, falling back to the Discord name of the web login when the bot has not named them yet; the alternative is always the login name; change it in `TokenGiftService`. The log line therefore carries guild display names where `/casino tokens gift` logs account usernames, because the casino stores no usernames; the alternative is the sender's username from the login claims and the stored name for the recipient.
Decided during the run: a gift that moved the tokens always answers `ok`: a failed balance read after the transfer sends `balance: null` (the client leaves the header alone), skips the recipient's push when their balance is unknown, and the failure is logged as an error, so the member never retries a gift already made; the alternative is failing the call; change it in `TokenGiftService` and `CasinoHub.GiftTokens`.
Visible after: gifting and the token history in the browser.
Needs you: gift a small amount to a second account and compare both histories on the web and in Discord (at the end).

### #417.3 Statistics and leaderboards

Depends on: #417.1.

- [x] Bot: per-user `Game` query, `GetGameStatistics(string)`, balance tie order, `LeaderboardGame` in `/casino leaderboard`; tests (AC6, AC7).
- [x] Casino: `Statistics`, `TokenLeaderboard`, `GameLeaderboard`, cache; hub tests; `CasinoWeb/README.md`. Client: two screens; vitest; screenshots.
- [x] `docs/casino.md`: Slots and Texas Hold'em are now in the leaderboard filter.

Decided during the run: a game filter the web does not know is refused with a `HubException` carrying the new code `unknown-game` (`HubErrors.UnknownGame`, listed in the client's `HUB_ERRORS`), as the other refusals are, instead of a status field in the answer; the alternative is a result with a status; change it in `CasinoHub.GameLeaderboard` and `refusal.ts`.
Decided during the run: `LeaderboardGame` and the filter names (`LeaderboardGames.Names`) live in `DiscordBot/Domain/Casino/LeaderboardGame.cs`, so Discord's choices and the web's allow-list share one list, and Discord's choice for the five-card draw reads `Poker (five-card draw)` now that Texas Hold'em sits beside it (the stored name stays `Poker`); the alternative is the enum in the module file and a copy of the names in the casino, or the old label `Poker`; change it in that file.
Decided during the run: the web shows a member without a stored name (including the member's own row) as `Unknown User`, as Discord does, and groups digits in profits (`+1,200`) where Discord's statistics print `+1200`; the values are the same. The alternative is the login name on the member's own row and ungrouped numbers; change it in `LeaderboardService` and `views/numbers.ts`.
Decided during the run: equal balances are ordered by `UserID COLLATE "C"` (byte order, like the ordinal tie order of the game leaderboard) in `GetTopTokenHolders`; the alternative is the database's collation; change it in `CasinoRepository.cs`.
Visible after: Statistics and Leaderboards screens; Slots and Texas Hold'em in Discord's leaderboard filter.
Needs you: compare the web numbers with `/casino statistics` and `/casino leaderboard` (at the end).

### #417.4 Rules in each game

- [x] Client: `Rules` sections for Slots, Blackjack and Poker; vitest (AC8).

Visible after: rules under each game.
Needs you: read them (at the end).

### #417.5 Tables for several games

- [x] `TableGameKind`, `MinPlayers`, per-kind factory, presets, seats, keys, log prefixes, `Kind` in snapshots, `GameRestorer` prefixes, hub `TableCreate(kind, stake)` and `TablesInfo`, client updated for poker only; existing tests green plus a restore test from a current poker save (AC14).

Decided during the run: only poker has presets (`TableKinds.Presets`), so `TableCreate` answers `badStakes` for Blackjack and Rock Paper Scissors and `GetState` lists poker alone under `tables.kinds`; the bet presets 10, 50 and 250 arrive with each game's table game in #417.6 and #417.7, since no game exists to build before then; the alternative is defining the presets now with a factory that throws; change it in `TableKinds.Presets`.
Decided during the run: the table factory is `Func<TableGameKind, TableStakes, ITableGame>` and `ITableGame` carries its own `Kind` and `MinPlayers`, so `Table` reads the kind (keys, log prefix, snapshot) from its game instead of taking it as another constructor argument; `TableLedger` takes the kind per call because one ledger serves every table; the alternative is a `Kind` argument on `Table`; change it in `Table.cs` and `TableService.NewTable`.
Decided during the run: the lobby-wide error line for a failed push of the tables list starts with `WebTables` (the plan names only the three per-game prefixes), since the list spans every game; the alternative is `WebPoker`; change it in `TableService.PublishListAsync`.
Decided during the run: on the wire the game is the lower-case-first enum name (`poker`, `blackjack`, `rockPaperScissors`, as the other statuses are worded) and `TableCreate` parses it ignoring case, answering `badStakes` for a number or an unknown word; `GetState` names its field `tables` (`TablesInfo` with `kinds`, each with its `stakes`); the alternative is the enum's number or a separate refusal code; change it in `TableWire` and `TablesInfo`.
Visible after: nothing: poker plays as before.
Needs you: nothing.

### #417.6 Blackjack tables

Depends on: #417.5.

- [x] `BlackjackTableGame`, save and restore, AI seats, `BlackjackTableAct`, DTOs; unit, restore and hub tests (AC10, AC12, AC13); `CasinoWeb/README.md`.
- [x] Blackjack's presets (bets 10, 50, 250) and its `TableKinds` entries (`Presets`, `MinBalance`, `MaxStake`), with the poker-only assertions in `TableKindsTests` and `TableHubTests` updated.

Decided during the run: a Blackjack table's hand travels in a new `blackjackHand` field of `TableViewDto`, next to the poker `hand` (null at the other game), not in one polymorphic `hand`; the existing poker DTO and its tests keep their shape and each game's client reads its own typed field, so #417.7 adds `rpsHand` the same way; the alternative is one `hand` with a JSON type discriminator; change it in `TableHubModels.cs`.
Decided during the run: `Table` deals a hand with no human candidate in it unless the game says `NeedsHuman` (`ITableGame`, false by default, true at Blackjack: one AI seat is enough for `MinPlayers` 1, so AC10 needs it), which leaves poker as before (AC14); the alternative is the rule for every game; change it in `ITableGame` and `Table.StartHandAsync`.
Decided during the run: `TableService.ActAsync` takes the game the action is for (default poker) and refuses `notAllowed` at another game's table, so `BlackjackTableAct("stand")` at a poker table (or `PokerAct("fold")` at a Blackjack table) cannot act there; the alternative is each game's own action words doing the check; change it in `TableService.ActAsync`.
Decided during the run: the options of the player to act always offer `doubleDown`, and a double down the balance cannot cover is refused as `insufficientBalance` (the hand goes on), since the table game does not know balances and `LimitStake` changes nothing (AC10); the alternative is hiding it from the view with the balance read on each push; change it in `BlackjackTableGame.Round.View`.
Visible after: nothing in the browser yet.
Needs you: nothing.

### #417.7 Rock Paper Scissors tables

Depends on: #417.5.

- [x] Pure rules, `RpsTableGame`, save and restore, AI seats, `RpsChoose`, DTOs; unit, restore and hub tests (AC11, AC12, AC13); `CasinoWeb/README.md`.
- [x] Rock Paper Scissors' presets (bets 10, 50, 250) and its `TableKinds` entries (`Presets`, `MinBalance`, `MaxStake`), with the poker-only assertions in `TableKindsTests` and `TableHubTests` updated.

Decided during the run: a Rock Paper Scissors hand travels in a new `rpsHand` field of `TableViewDto` (next to `hand` and `blackjackHand`), with `rpsHand.seats[].chosen` telling who has chosen and `choice` null for everyone, the first chooser included, until both chose; a hand that ended by a timeout or a leave never shows a choice, since both never chose, so the client keeps its own choice to show it meanwhile; the alternative is showing a player their own choice and the choices of a forfeited hand; change it in `RpsTableGame.View`.
Decided during the run: a turn that runs out is played as the internal action word `timeout`, which `RpsTableGame.Act` turns into a forfeit and `Price` refuses from clients (`notAllowed`), so no client can forfeit on purpose by sending it; the alternative is a dedicated method on `ITableGame`; change it in `RpsTableGame`.
Decided during the run: the first chooser is the lower seat for a new pair and then the seat that did not choose first last hand, saved as `RpsGameSnapshot.First` (and `PreviousFirst` for a cancelled deal) so a restart keeps the alternation; the alternative is the alternation counted from the hand number; change it in `RpsTableGame.Deal`.
Visible after: nothing in the browser yet.
Needs you: nothing.

### #417.8 Blackjack tables in the browser

Depends on: #417.6.

- [x] Lobby entry `Blackjack tables`, tables list by kind, table screen and scene, `Rules` section, reload resume; vitest; screenshots (AC8, AC9).
- [x] `docs/casino.md`, `docs/features.md`, `CasinoWeb/ClientApp/AGENTS.md`.

Decided during the run: the user chose to keep a shared `TableGame` base class that `PokerGame` and `BlackjackTableGame` extend, with poker's controller moved into it (tables list, seating, pushes, reconnects, balance refresh, refusal words), and `#417.9` extends it too; the alternative is a copy of the controller per game; change it in `src/games/tables/tableGame.ts`.
Decided during the run: the Blackjack tables list and table screen refuse a double down the balance cannot cover with the words `Your balance does not cover a second bet, so you cannot double down. Choose again.` (`refusalText` takes the game's kind), since poker's `your stake was lowered` is false where a bet never changes; the alternative is one wording for every game; change it in `games/tables/tableGame.ts`.
Decided during the run: the Blackjack tables page reuses the poker page's layout and `.poker-*` styles and the poker seat geometry (`poker/layout.ts`), and the lobby entry (`blackjack-tables`, between Blackjack and Poker) opens it; the alternative is renaming those styles to a game-neutral name, which touches the poker page and its tests; change it in `style.css` and the two pages.
Decided during the run: `renderTables(kind, handlers)` words the stakes per game: poker `Blinds 1/2`, the one-bet games `Bet 10` (select label `Bet`, option text `(needs 10 tokens to sit, up to 20 per hand with a double down)` for Blackjack); the alternative is one wording for every game; change it in `views/tables.ts`.
Visible after: Blackjack tables playable locally, with AI seats.
Needs you: nothing until #417.9.

### #417.9 Rock Paper Scissors in the browser

Depends on: #417.7, #417.8.

- [x] Lobby entry `Rock Paper Scissors`, table screen, `Rules` section; vitest; screenshots (AC8, AC9).
- [x] `docs/casino.md`, `docs/features.md`, `CasinoWeb/ClientApp/AGENTS.md`.

Decided during the run: the page keeps the member's own choice in the controller (`RpsGame.myChoice`) and shows it only while the server says their seat has chosen and shows no choice yet, with `hidden until both have chosen` beside it, and `not revealed because the hand ended early` after a forfeit; the alternative is showing only that the seat has chosen; change it in `rpsGame.ts` and `rpsPage.ts` (`handLine`).
Decided during the run: the lobby entry `Rock Paper Scissors` (`rock-paper-scissors`) sits last, after Poker, and the bet option reads `Bet 10 (needs 10 tokens to sit)` without a per-hand maximum, since the bet is all a hand takes; the alternative is the entry beside the other table games and the poker wording; change it in `views/lobby.ts` and `views/tables.ts`.
Visible after: Rock Paper Scissors tables playable locally, with AI seats.
Needs you: on dev, play a Blackjack table and a Rock Paper Scissors hand with two accounts, restart the casino pod mid-hand and check the hand carries on (at the end).
