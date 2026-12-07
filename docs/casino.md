# Casino Module Architecture

## Overview

The Casino module is a comprehensive gaming system for the Discord bot that enables users to play various casino-style games (Blackjack, Poker, Rock Paper Scissors) within Discord channels. The architecture follows a layered approach with clear separation of concerns between user interface, business logic, game logic, and data persistence.

## Architecture Components

### 1. User Interface Layer

#### CasinoSlashModule (`Modules/Fun/Casino/CasinoSlashModule.cs`)

- **Primary Interface**: Handles all Discord slash commands and component interactions

- **Key Features**:
  - Token management commands (`/casino tokens balance`, `/casino tokens gift`, `/casino tokens daily`)
  - Token leaderboards (`/casino tokens leaderboard`)

- **Responsibilities**:
  - Input validation and permission checking
  - Discord interaction handling (slash commands, buttons, modals)
  - Response formatting and error handling
  - Delegating business logic to services

#### CasinoSlashModule.Games (`Modules/Fun/Casino/CasinoSlashModule.Games.cs`)

- **Game Interface**: Handles game-specific interactions and component callbacks

- **Key Features**:
  - Game creation and management (`/casino game`, `/casino rules`)
  - Game Statistics and leaderboards (`/casino statistics`, `/casino leaderboard`)
  - Game session management (join, leave, ready, play again)
  - Player actions (hit, stand, bet, etc.)
  - AI player management
  - Real-time game state updates

### 2. Service Layer

#### CasinoService (`Services/Fun/Casino/CasinoService.cs`)

- **User Management**: Core service for token and user data management

- **Key Features**:
  - User creation and token balance management: every balance change is one atomic SQL statement (see "Balance changes" below)
  - Transaction recording and audit trails
  - Daily reward system
  - Game statistics and leaderboard generation
  - Admin token management

- **Responsibilities**:
  - Database interactions for user data
  - Token transfer and validation
  - Statistical data aggregation

#### GameService (`Services/Fun/Casino/GameService.cs`)

- **Session Management**: Manages active game sessions and player interactions

- **Key Features**:
  - Game session lifecycle (create, join, end, remove)
  - Game type factory pattern for different games
  - Player action validation and processing
  - Payout calculation and distribution

- **Responsibilities**:
  - Creating game instances and Discord wrappers
  - Managing active session collection
  - Coordinating between game logic and user service

### 3. Domain Layer

#### Game Abstraction

##### ICasinoGame Interface (`Domain/Casino/Game.cs`)

- **Contract**: Defines the interface all casino games must implement

- **Key Methods**:
  - `StartGame()`, `EndGame()`, `DoPlayerAction()`
  - `HasNextDealerAction()`, `DoNextDealerAction()`
  - `HasNextAIAction()`, `DoNextAIAction()`
  - `GetPlayerGameResult()`, `CalculatePayout()`

##### ACasinoGame&lt;TPlayerData, TPlayerAction&gt; (`Domain/Casino/Game.cs`)

- **Base Class**: Abstract implementation providing common game functionality

- **Generic Parameters**:
  - `TPlayerData`: Game-specific player state (cards, actions, etc.)
  - `TPlayerAction`: Enum defining possible player actions

- **Features**:
  - State management (NotStarted, InProgress, Finished, Abandoned)
  - Player data management with strongly-typed game data
  - Template method pattern for game flow

#### Session Management

##### IGameSession Interface (`Domain/Casino/GameSession.cs`)

- **Session Contract**: Defines game session management interface

- **Key Methods**:
  - Player management (add, remove, ready state)
  - Action processing and state queries
  - AI and dealer action handling

##### GameSession&lt;TGame&gt; (`Domain/Casino/GameSession.cs`)

- **Session Implementation**: Generic game session with strongly-typed game reference

- **Features**:
  - Player collection management
  - Game state validation and auto-start logic
  - Maximum seats and player count enforcement

##### IDiscordGameSession Interface (`Domain/Casino/DiscordGameSession.cs`)

- **Discord Integration**: Extends game sessions with Discord-specific functionality

- **Key Methods**:
  - `GenerateEmbedAndButtons()`: Creates Discord UI components
  - `GenerateRules()`: Provides game rule explanations
  - `ShowHand()`: Returns private hand information

##### DiscordGameSession&lt;TGame&gt; (`Domain/Casino/DiscordGameSession.cs`)

- **Discord Wrapper**: Abstract base for Discord-integrated game sessions

- **Features**:
  - Discord context management (guild, client, user)
  - Embed and component generation
  - Player name resolution and formatting
  - Results display and payout information

#### Specific Game Implementations

##### Blackjack (`Domain/Casino/Games/Cards/Blackjack/`)

- **BlackjackPlayerAction**: Hit, Stand, DoubleDown actions
- **BlackjackPlayerData**: Player cards and action history
- **Blackjack**: Core game logic with dealer AI and payout calculation
- **BlackjackDiscordGameSession** (`Domain/Casino/Discord/`): Discord UI for blackjack games

##### Poker (`Domain/Casino/Games/Cards/Poker/`)

Five-card draw: each player is dealt five cards, may replace some once, and the best hand wins. It is not Texas Hold'em; the web casino's Hold'em tables are separate (see Web Casino: Tables and Poker).

- **PokerPlayerAction**: Call, Raise, Fold, Check actions
- **PokerPlayerData**: Hole cards, betting state
- **Poker**: Five-card draw implementation
- **PokerHelper**: Hand ranking and comparison, also used by the web Hold'em tables
- **PokerDiscordGameSession** (`Domain/Casino/Discord/`): Discord UI with private hand support

##### Rock Paper Scissors (`Domain/Casino/Games/RockPaperScissors/`)

- **RPSPlayerAction**: Rock, Paper, Scissors choices
- **RockPaperScissors**: Simple simultaneous choice game
- **RockPaperScissorsDiscordGameSession** (`Domain/Casino/Discord/`): Discord UI for RPS

### 4. Data Layer

#### Domain Models

- **CasinoUser**: User profile with token balance and statistics
- **GamePlayer**: Base player representation
- **DiscordGamePlayer**: Discord-specific player with user ID and AI support
- **Card, Deck**: Card game utilities

#### Database Integration

- **DatabaseService**: Handles all database operations
- **Transaction logging**: Audit trail for all token movements
- **Statistics tracking**: Game results and player performance data

#### Member names

`casino_users.DisplayName` (`text`, `NULL` when unknown or when the member left the guild) holds each account's current display name. The web casino has no bot token and cannot look members up, so the bot writes the names where the casino already reads balances, and the casino only reads them; the bot is the only writer.

- **Column.** `DatabaseService` adds it at every start with `CasinoProps.EnsureStatements` (`ALTER TABLE IF EXISTS ... ADD COLUMN IF NOT EXISTS`), independently of the casino tables' creation. Existing rows keep every value. The casino never alters tables, so a casino deployed before the bot has no column yet: it reads names as unknown until the bot has started once.
- **Sync.** `CasinoMemberSyncService` (resolved in `Ready`) reads the guild through `ICasinoMemberSource` (`GuildCasinoMemberSource` in production, a fake in tests). A full pass over `casino_users` runs at start and every 10 minutes: it names new accounts, picks up renames and heals missed gateway events. A join, leave or rename also updates its row at once. A name is emptied only when the guild is connected and `HasAllMembers`, since a member missing from an incomplete cache may only not be downloaded yet.
- **Reset.** `ResetAllCasinoData` deletes the accounts and their names; an account created afterwards is named by the next pass.

## Slots

A solo three-reel slot machine with one payline and a jackpot shared by the whole server. Players run `/casino slots spin bet:<1-100>` and get a private reply with an animated GIF of the reels stopping, then buttons to spin again. `/casino slots info` shows the paytable, the rules and the current jackpot.

### Why it is not a table game

Slots has no join, ready or seats, so it does not go through `GameSession` / `CasinoGame` / `GameService`. It has its own engine, service and commands. Its settled spins are `Game` transactions with `game = Slots`, so they appear in `/casino statistics`, the token history and the global leaderboard. The leaderboard's per-game filter (`LeaderboardGame`) lists Slots.

### Pieces

| Piece | Path | Holds |
| --- | --- | --- |
| Engine | `Domain/Casino/Slots/` | Pure rules, no Discord: symbols, the three reel strips, the paytable, `Spin` / `Respin` over an `ISlotRandom` (cryptographically secure in production, seeded in tests), the settlement math (`SlotSettlementMath`) and the exact-return analysis (`SlotReturnAnalysis`) |
| Service | `Services/Fun/Casino/SlotsService.cs` | Validates the bet, guards against a second spin of the same player, spins, settles the player and the jackpot, renders the GIF, keeps the pending hold offers in memory. Balances and the jackpot go through `ISlotsLedger` (`CasinoSlotsLedger` in production) so the service is tested without a database |
| Renderer | `Services/Fun/Casino/SlotsRenderer.cs` | The GIF (Magick.NET) and the static picture, one render at a time. Resolved and warmed in the `Ready` handler so no player waits for the first render |
| Messages | `Services/Fun/Casino/SlotsMessageBuilder.cs` | The private result, the public announcement, the buttons and the info page |
| Commands | `Modules/Fun/Casino/CasinoSlashModule.Slots.cs` | `/casino slots spin` and `info`, and the `slots_spin`, `slots_hold` and `slots_respin` buttons |
| Art | `Assets/slots/` | Fluent Emoji 3D PNGs (MIT, notice beside them); the red 7 is drawn from `Assets/fonts/ConsolasBold.ttf`. The `Dockerfile` copies this folder explicitly |

### Rules

- **Paytable:** three of a kind (🍋 3×, 🍇 5×, 🔔 10×, ⭐ 20×, 🍒 25×, 7️⃣ 100×, 💎 the jackpot) or exactly two of a symbol anywhere on the line (🍇, 🔔, ⭐ and 🍒 2×, 7️⃣ 3×; lemon and diamond pairs pay nothing, so two diamonds stay a near miss that can offer a hold). The design favours frequent small wins so a player's tokens last: no line only gives the bet back, a rarer three of a kind always pays more, and in a simulation of players starting with 20 tokens at 1 per spin, half last more than about 100 spins.
- **Return to players:** the paytable, the strips and the 5% jackpot contribution are tuned together and guarded by `SlotMachineTests`, which enumerates every reel combination (no simulation): the return is between 92% and 96% (about 94.4%), wins land on 1 spin in 3 to 4 (about 1 in 3.65), and three diamonds on about 1 spin in 3,000-10,000 (about 1 in 8,400, holds included). The figure assumes the jackpot at its long-run size; as with any shared progressive jackpot, a player who only plays when the pot is far above it has an edge.
- **Jackpot:** 5% of every paid bet, small bets included, is added to the pot (kept in hundredths of a token so a 1-token bet adds exactly 0.05). Three diamonds pay `bet / 100` of the pot, rounded down to whole tokens, so a 100-token bet takes it all and the rest stays in the pot. The pot is topped up to 1,000 tokens when a win leaves it lower.
- **Hold and respin:** about 1 losing spin in 4 offers a hold. The player toggles a hold per reel, then takes one free respin of the other reels at the original bet. A respin feeds nothing, never offers another hold, and an offer can be used once (`SlotsService` removes it when spent, because the engine itself would accept a second respin). It expires after 10 minutes, at the player's next spin, or at a bot restart. Button ids carry the offer id, so a button of an older message is refused. `SlotsService` serves the offers from memory and tells an `ISlotsHoldStore` as they change (a new offer, each toggle, a spend, an end): the bot's default store keeps nothing, so its offers stay in memory, and the web casino's store saves them (see Web Casino).
- **Public posts:** a jackpot and any win on a line that lands less than once in 200 first spins (`SlotMachine.PublicWinOneIn`; currently three bells and better) are also posted in the channel with the GIF, naming the player without pinging them. The web casino announces its own big wins the same way, through a webhook (see Web Casino). Each paytable line's chance is computed exactly from the reel strips, so retuning the reels keeps the rule right. Expect about one post per 190 spins.
- **Failures:** the spin is settled before the GIF is rendered, so a rendering failure only costs the animation: the reply is the text result. The bet is reserved first and the jackpot is claimed before the player is credited; when crediting fails after a claim, the amount and the player are logged as an error so an admin can credit it with `/admin casino tokens-add`. Any other failed crediting of a win is logged the same way, with the payout and bet. A spin or respin is refused and logged, before anything changes and without spending a hold offer, when the `casino_jackpot` row is missing or below its floor; a jackpot claim that returns nothing is treated as the same fault.

### Balance changes

A balance is never read and written back as a total: two changes for the same player at the same moment would overwrite each other. `ICasinoRepo` changes it with single `UPDATE ... RETURNING` statements, which PostgreSQL runs one after the other for the same row:

| Statement | Used by | Behavior |
| --- | --- | --- |
| `AdjustTokens` | `CasinoService.UpdateUserTokens`: table-game payouts, slots payouts, admin add | Adds a signed amount, stops at 0 |
| `TryDebitTokens` | `CasinoService.TryReserveTokens`: the slots bet | Subtracts only when the balance covers it |
| `TransferTokens` | `/casino tokens gift` and the web casino's Gift (`CasinoHub.GiftTokens`) | Debits the sender and credits the receiver in one statement, locking both rows in user ID order so opposite gifts cannot deadlock |
| `ClaimDailyReward` | `/casino tokens daily` and the web casino's header button (`CasinoHub.ClaimDailyReward`) | Pays only when the last claim is old enough, so a double claim pays once |

The slots bet is taken with `TryDebitTokens` before the spin. The payout is credited at settlement and one `Game` transaction records the net result. A spin that fails before settlement gives the bet back without a history row; a failed settlement of a win keeps the bet taken and logs the payout owed. The admin `set` command is the one absolute write, by intent. `CasinoServiceTests` runs these against a real PostgreSQL started with Testcontainers.

### Jackpot storage

The `casino_jackpot` table (`Id integer PRIMARY KEY, Amount bigint, UpdatedAt timestamptz`) holds one row, `Id = 1`. `DatabaseService` creates it and the row with `JackpotProps.EnsureStatements` on every start, independently of the casino tables, which are only created when `casino_users` is missing. `ICasinoRepo` has three methods: `GetJackpot`, `AddJackpotContribution` and `ClaimJackpotShare`, the last one a single atomic statement that locks the row, takes the share and applies the floor.

### Known limits

- Pending bets in table games are not counted against the balance used for the bet check (#347).
- Table-game bets are not reserved while a game runs: a player can join games with tokens they then spend elsewhere, and a loss that exceeds the balance at settlement stops at 0 (#347).
- A bot restart between the reservation and the settlement of a slots spin loses that bet, with no history row and no log. The window is a few database round trips. The web casino records its slots bets in play and gives them back at the next start. A web jackpot share claimed (`SlotsService` claims it before paying) just before a crash is lost: the window is a few milliseconds on about one spin in 8,400.
- A web slots hold offer is saved on a best-effort basis, so after a crash: an offer whose save failed is not restored, a toggle whose save failed restores the held reels of the last save that worked, and an offer ended by a new spin whose saved copy could not be deleted (with no new offer to overwrite it) comes back if the crash falls within its 10 minutes, for one free respin the player had forfeited. Spending an offer never has this gap: its saved copy is deleted before the respin is paid, and the respin is refused when that delete fails.
- A web blackjack hand that ends in the same call as a failed save (a natural blackjack, say) is still paid: the hand ends there and its bet in play makes the payment happen once. A crash right then finds no save, so the next start gives back only the bet, not the win.

## Web Casino

`CasinoWeb/` lets guild members play slots, solo Blackjack, shared Blackjack tables, Texas Hold'em tables and Rock Paper Scissors tables in the browser, on the same balance as the Discord casino. Setup, settings and the hub's methods are in `CasinoWeb/README.md`; deployment is in `docs/deployment.md`.

- **A separate process.** It references the `DiscordBot` project and reuses `CasinoService`, `SlotsService` and the Blackjack rules as they are, but never runs inside the bot and never holds the bot token. Balances stay correct across both processes because every change is one relative SQL statement (`docs/decisions.md` D4). Open Blackjack hands and slots hold offers live in the process that created them, and a copy of each is saved so a restart gives them back (see Blackjack and Bets in play).
- **Bets in play.** The casino owns two tables, created at start with `CREATE TABLE IF NOT EXISTS` (the bot never reads them): `casino_web_stakes` (`Game`, `UserId`, `Amount`, `UpdatedAt`, primary key `(Game, UserId)`) and `casino_web_games` (saved games: one row per open table `poker:<table>` (the other games' tables use `bjtable:<table>` and `rps:<table>`), per open blackjack hand `blackjack:<handId>` and per slots hold offer `slots-offer:<user>`, whose state is protected, see Poker, Blackjack and Slots). `IWebCasinoStore` (`CasinoWeb/Data/`, `PostgresWebCasinoStore`) is the only way the web games move tokens: taking tokens for a game (a poker blind, bet, call or raise, a blackjack bet or double down, a slots bet) is one database transaction that adds the amount to the player's bet in play and takes it from the balance, only when the balance covers it. The key names the hand: `poker:<table>:<hand>` (`bjtable:` and `rps:` for the other games' tables), `blackjack:<handId>`, `slots:<user>`. Paying a game credits the balance, writes the same `Game` history row as `CasinoService.UpdateUserTokens` (through `ICasinoRepo`'s own statements, bound to the transaction) and deletes the bet in the same transaction; giving back, whole or in part, credits the balance without a history row and lowers or deletes the bet. A payout or give-back whose bet is already gone pays nothing, so a step that runs twice never pays twice. A step that fails changes nothing and leaves the bet in play; a bet left that way and found under the same key by a later game (a slots player's next spin, a table id reused after a restart) is given back in that game's settlement, above what the game itself took, and logged as left in play. When a winning slots spin cannot be settled, `WebSlotsLedger` takes its bet out of play without paying it, so `SlotsService`'s log of the payout owed stays true and the next start does not also give the bet back. `GameRestorer`, a hosted service registered first, creates the tables, puts the saved poker tables, blackjack hands and unexpired slots hold offers back (see Poker, A stop or crash, and Blackjack), gives every bet left in play that no restored game holds back, logging each (`CasinoStart: gave back N tokens to user U, game G`), and deletes the saved games it did not restore, all before the casino takes requests; a database that cannot be read stops the start. `WebSlotsLedger` wraps the bot's `CasinoSlotsLedger` (the jackpot and balance reads stay its) for the casino only; the bot keeps using `CasinoSlotsLedger` directly. A free respin has no bet and is only credited.
- **Seams in the bot.** `ICasinoDatabase` (implemented by `DatabaseService`) gives `CasinoService` the repository without the bot's schema setup: the casino implements it from the connection string alone, and the bot owns the schema. `SlotsService` accepts a `null` renderer and then returns no GIF, since the browser animates the reels; the picture of an announced win comes from a separate `SlotsRenderer` of the casino, reading the art from `Casino:AssetsPath`.
- **Login.** Discord OAuth2 on the bot's application. At login the member's guild membership is checked with their own access token, and rechecked at most every 10 minutes (on cookie validation and on every hub call), so a removed member is refused soon after. Hub connections are `[Authorize]`d and refuse a WebSocket `Origin` that is not the site's own.
- **Hub.** One SignalR hub, `CasinoHub`. The server makes every decision; the client sends intents (`SlotsSpin`, `BlackjackDeal`, `BlackjackAct`, …) and animates the results. A filter limits each player to 5 game actions per second and refuses actions while `Casino.Enabled` is false.
- **Gifts, history and names.** The lobby's `Tokens` list opens History, Statistics, Leaderboards and Gift. `CasinoHub.MembersSearch` lists up to 10 casino accounts whose `DisplayName` contains the typed text (2 to 32 characters, case ignored, `%` and `_` literal; accounts without a name, so members who left, and the member themselves are never listed; names starting with the text first, then alphabetical). `GiftTokens` calls the same `CasinoService.TransferTokens` as `/casino tokens gift`, so both sides get the same `Gift` rows, and refuses an amount below 1, a balance that does not cover it, the member themselves and a recipient the search would not list; it logs `Token Gift: <from> gifted <n> tokens to <to>` with the stored display names (the casino keeps no usernames, which the Discord command logs) and pushes `BalanceChanged` to the recipient's connections, whose header adds the tokens and shows who sent them. A failure after the tokens moved (a balance read, the push) is logged and the gift still answers `ok`, with a `null` balance when the sender's could not be read, so the member never retries a gift already made. Web gifts are not posted in Discord. `History` pages the member's transactions by row ID, 20 at a time, so rows added meanwhile never shift a page, and words each row with the bot's own `TransactionFormatter`, given the stored names instead of the guild cache; a partner or admin without a name gets Discord's fallback title. `MemberDirectory` reads the names; when the name column does not exist yet (the casino deployed before the bot) it answers with no names, logs one warning and keeps trying, so the pages show fallback titles and the recipient search is empty until the bot has started.
- **Statistics and leaderboards.** `Statistics` answers the numbers of `/casino statistics` (wins, losses, win rate, net and average profit per game, the most played first, a game with no stored name as `Unknown Game`) from `CasinoService.GetGameStatistics(userId)`, which the Discord command also uses, reading only that member's `Game` rows. `TokenLeaderboard` and `GameLeaderboard(game)` answer the rankings of `/casino tokens leaderboard` (top 15 balances, equal balances by account ID in both Discord and the web) and `/casino leaderboard` (top 9 scores, `win rate × log10(games + 1)`), each with the member's own row when outside the top. The game filter is `null` (all games) or one of `LeaderboardGames.Names` (`Slots`, `Blackjack`, `Texas Hold'em`, `Rock Paper Scissors`, `Poker`, the five-card draw), checked before anything runs; any other text is refused with `unknown-game`. `LeaderboardService` computes each full ranking once a minute per filter with one computation in flight (`SharedCache`), as the game ranking reads every `Game` transaction, and cuts the top and the member's row from it per request; a failed computation is not kept. Names come from `MemberDirectory`, `Unknown User` for a member who left or has no stored name, as in Discord.
- **Daily reward.** The header shows `Claim <amount> tokens`, or `Next daily in 5h 12m` counting down, and `CasinoHub.ClaimDailyReward` calls the same `CasinoService.TryClaimDailyReward` as `/casino tokens daily`: same amount and interval, one payment when Discord and the web claim at once, and a `DailyReward` transaction in the history. `/api/me` carries the amount and the seconds until the next claim (the server sends seconds, not a time, so the player's clock cannot skew the countdown); there is no button while the casino is closed. The header adds the awarded tokens to the balance it shows, and an open Blackjack table raises its bet limit.
- **Blackjack.** `WebBlackjackService` keeps one `GameSession<Blackjack>` per player, with the bet taken from the balance before the deal (a double down reserves a second bet first) and `bet + payout` credited when the hand ends, recorded as one `Game` transaction of the net amount. A hand idle for `Casino.GameTimeoutMinutes` stands and settles. A restart keeps the open hand (see below), so the bet stays in play with it; the Discord table games do not reserve bets yet (#347).
- **Blackjack and a restart.** `Blackjack` can deal from a given deck order (`new Blackjack(deck)`, the bot's default still shuffles) and exposes the order it dealt from (`DealtDeck`). The hand is saved to `blackjack:<handId>` as the deck order, the bet and the player's actions (`BlackjackSave`; the dealer's play follows from the cards), after the deal and after every action, inside the player's gate and after the money moved. A blackjack on the deal is saved before it is paid; when that save fails the hand is paid anyway, since it ends in the same call and its bet in play makes the payment happen once. The save is deleted once the hand is paid; a settlement that fails keeps it, so the next start pays it. At the next start `GameRestorer` replays each saved hand into the same hand id, cards, dealer card, remaining deck and bet (a double down included), so the next action plays on, and the idle timeout counts from the restore. A hand whose bet in play is gone was already paid or given back and is dropped, nothing paid; a bet in play above what the saved hand reserved (a double down the crash kept out of the save) has the surplus given back; a bet below it, or a save that cannot be read or replayed, drops the hand and gives its bet back (`CasinoStart: ERROR dropped the saved game blackjack:<handId>`); a saved hand the actions had already ended is settled at once through the same settlement, which pays nothing when the bet is gone. A graceful stop refuses new deals and actions (they answer `failed`), waits for the ones under way and leaves the hands, their saves and their bets in play as they are.
- **Slots hold offers and a restart.** The casino's `ISlotsHoldStore` (`WebSlotsHoldStore`) saves each offer (id, the losing spin, bet, held reels, expiry) to `slots-offer:<user>` when it is made and at each toggle, and deletes it when it ends. Spending an offer deletes the saved copy before the free respin is paid, and refuses the respin (the offer stays) when that delete fails, so a crash costs at most the free respin, never a second one. At start `GameRestorer` puts back every unexpired offer that was saved, with its held reels as last saved and its expiry, deletes the lapsed and unreadable ones, and starts the offer counter above the highest id it read, so a new offer never takes an id a page may still hold. The pages need nothing: the offer keeps its id, and a page whose connection comes back sends the same toggle or respin. A graceful stop makes `SlotsService` refuse new spins, respins and toggles and wait for the ones under way, toggles saving their offer included. The saves are best effort (see Known limits).
- **Big-win announcements.** A web spin or respin that `SlotsPlay.PostPublicly` marks (a jackpot, or a line rarer than one spin in `SlotMachine.PublicWinOneIn`) is posted in the casino channel through a Discord webhook (`Casino:AnnouncementWebhookUrl`), so the web casino still never holds the bot token. `SlotsWinAnnouncer` reuses `SlotsMessageBuilder`, so the text matches the bot's; the embed title links to the web casino, the footer says the win was played on the web, and the picture is a static PNG of the reels (`SlotsRenderer.RenderStaticAsync`, the last frame of the bot's GIF) instead of the animation. The webhook's name and avatar, set in Discord, are the author members see; the player is named with a mention that pings nobody. The post runs in the background and is never retried: a webhook error, timeout or unreachable host, or a picture that cannot be drawn (the post then goes out without it), only costs the announcement and logs a warning, and the spin result is unaffected. The webhook address carries its token, so the announcement's HTTP client drops the default request logging and no log line contains it. A hosted service draws one picture at start to load the art (`slots pictures ready` in the log). The setting is required outside Development, where an empty value turns the announcements off.
- **Headers.** Every response, error pages included, carries a Content-Security-Policy that allows only the site's own scripts and styles (plus Discord avatars), `nosniff`, and HSTS when the public address is HTTPS. `index.html` is sent with `Cache-Control: no-cache` so a deploy is picked up at once.

### Tables and Poker

Texas Hold'em tables are the web casino's multiplayer game: members share a table of up to 6 seats, live, on the Discord casino's token balance. The table system holds tables of several games (`TableGameKind`: Poker, Blackjack, RockPaperScissors), each built by a factory from its kind over a thin `ITableGame`, which supplies the seats (`MaxSeats`), the players a hand needs (`MinPlayers`), the balance to sit and the most one hand commits; `TableRules` keeps what every table shares (20 tables in all, the 30 s turn, the 60 s grace, 2 missed turns, 5 s between hands). Each game has its own screen in the browser: Poker (`PokerTableGame`), Blackjack (`BlackjackTableGame`) and Rock Paper Scissors (`RpsTableGame`, two seats, drawn in words and symbols with no canvas). A game's presets (`TableKinds.Presets`) are what the lobby offers: a game without presets cannot be created.

| Piece | Path | Holds |
| --- | --- | --- |
| Rules engine | `CasinoWeb/Games/Poker/` | `HoldemHand`: pure rules with no tokens or time. Blinds and button, no-limit betting, side pots, the best five of seven cards (through `PokerHelper`), split pots. The deck is shuffled with `RandomNumberGenerator` because players compete against each other; tests deal fixed cards through a seam |
| Table | `CasinoWeb/Tables/Table.cs` | Seats, watchers, presence, the turn deadline and missed turns. Every change runs through one `SemaphoreSlim` gate per table, and pushes leave in order |
| Registry | `CasinoWeb/Tables/TableService.cs` | Lobby summaries of every game, one seat per member across all games, at most 20 open tables in all, AI seats, restoring saved tables at start |
| Ledger | `CasinoWeb/Tables/TableLedger.cs` | Takes each blind, bet and call from the balance through `IWebCasinoStore.TryDebitAsync` (a bet in play of the hand), credits the winnings at the end of the hand |
| Presence | `CasinoWeb/Tables/PresenceTracker.cs` | Counts connections per user from the hub's connect and disconnect, so a SignalR reconnect (a new connection) is not a departure |
| Clock | `CasinoWeb/Tables/TablesSweeper.cs` | A hosted service ticking every second (`TimeProvider`): turn deadlines, the grace period, the next hand, AI moves. Its `StopAsync` makes every table save itself once more |
| Hub and pushes | `CasinoWeb/Hubs/`, `HubTableNotifier` | The table methods of `CasinoHub`, `TablesChanged` to every connection and `TableUpdated` to each seated member and watcher with their own view |
| Client | `CasinoWeb/ClientApp/src/games/tables/`, `src/games/poker/`, `src/games/blackjackTable/`, `src/games/rps/`, `src/views/tables.ts` | `TableGame` (the tables list, seating, pushes and reconnects of every game), each game's controller and page (a Phaser table for poker and Blackjack; Rock Paper Scissors in `src/games/rps/` is plain DOM), and the shared tables list per game; card drawing is shared with solo Blackjack in `src/games/cards/` |

- **Rules.** Stakes presets are 1/2, 5/10 and 25/50. A member sits with at least 10 big blinds and commits at most 100 big blinds, or their balance when the hand starts if lower, in one hand. A hand starts 5 s after the previous one ended when 2 seated players can cover 10 big blinds, and the button moves one seat each hand (heads-up, the button posts the small blind). An all-in for less than a full raise does not reopen the betting, and several short all-ins are not added up into a full raise. There are no burn cards.
- **Money.** A blind, bet, call or raise leaves the balance at once. When a balance spent in Discord no longer covers an action, the action is refused and the player's stake is lowered to what is left. At the end of a hand each player is credited their winnings and one `Game` transaction with `game = Texas Hold'em` records their net result, so `/casino statistics` and the history show it apart from Discord's five-card draw `Poker`. The per-game leaderboard filter lists Texas Hold'em too.
- **Hidden cards.** A player's hole cards are sent only to them while a hand runs; other players' cards are sent at showdown and only for hands still in. Folded hands and the deck never leave the server, and a watcher sees public information only.
- **Timers.** A turn lasts 30 s, then the server checks for the player if it can and folds otherwise; two missed turns in a row stand the player up at the end of the hand. When a seated player's last connection drops, the seat is kept for 60 s with turns still timing out; a reconnect shows the table with their own cards, and otherwise the player folds and leaves.
- **AI seats.** With `Casino__AllowAiSeats` true (local Development and the dev environment only), a seated player can add AI seats that take a fixed 100 big blinds each hand, check when free and otherwise call, with no ledger. Tokens a human wins from them are created out of nothing, so the setting is false by default and the server logs a warning at start when it is on.
- **A stop or crash.** One replica holds all tables, and a restart keeps them. A graceful stop refuses every new change (the table calls answer `closed`), lets the ones under way finish, saves each table once more and gives nothing back: the hands and their bets in play stay. A crash is the same without the last save. At the next start `GameRestorer` restores each saved table before the casino takes requests (`TableService.RestoreAsync`): the same id, stakes, seats (players who left mid-hand and AI seats included), hand number, button, board, pots, hole cards, player to act and tokens committed, the running hand rebuilt by replaying its journal. Restored tables count towards the 20-table limit, their members hold their seats (no second seat elsewhere) and a new table never takes their ids. Everyone starts away, with the 60 s grace counted from the restore: the turn in progress has no deadline until its player connects (then a fresh 30 s), or their grace ends and they fold and leave, and the next hand is dealt 5 s after the restore, only to the players who are back. The first connection of a seated user brings the seat back and pushes the view; a page that was only watching sends `TableWatch` again when its connection comes back. A table is restored however long ago it was saved. Open blackjack hands and slots hold offers survive the same way (see Blackjack and Slots hold offers in Web Casino): a graceful stop makes them refuse new changes, finish the ones under way and keep their saves and bets in play, and a crash is the same without the last change.
- **Reconciling with the bets in play.** The money moves first and the save follows, so a crash can fall between them, and the restore checks each running hand against the bets in play (`poker:<table>:<hand>`). A player's bet above what the saved hand holds is an action the save never recorded: the surplus is given back. A bet missing or below it means the money moved on without the game (an older image's start gave it back): the hand is cancelled, what is left of its bets is given back and the table is restored with no hand. A running hand last saved more than 10 minutes before the restore is cancelled the same way, the table kept. A finished hand nobody was paid for is paid at once, only to the players whose bets are still in play, so no one is paid twice. A settlement that fails at the restore for one player leaves their bet in play, which the give-back after the restore returns at that start, and logs the winnings owed (`could not settle … owed N tokens`), as a settlement that fails during play does. A saved game that cannot be read (other keys, corrupt bytes), cannot be replayed or contradicts itself is dropped on its own and its bets given back, each logged (`CasinoStart: ERROR dropped the saved game poker:<table>`), so one bad save cannot stop the casino from starting. A bet in play that no restored game holds, blackjack and slots ones included, is given back after the restore. A saved table whose key and content name different games, or whose game has no table game, is dropped the same way.
- **Saved tables.** After every change, inside the table's gate, the whole table is saved to `casino_web_games` (`Table.Snapshot()`): its id, game (`Kind`; a save without one is a poker table), stakes, seats (user, name, AI flag, missed turns, stand-up flag), hand number, AI count, and the hand it holds, with its participants (those who left it included), the button, and the hand's setup (seats and stakes, blinds, deck order) and the journal of the calls `PokerTableGame` accepted (`Act`, `Forfeit`, `CapStake`; a refused call is not journaled), which replays into the same hand because `HoldemHand` is pure. `GameSaves` writes it as versioned JSON protected with the casino's Data Protection keys (purpose `casino-games`), so the database shows no card. A closed table deletes its row; when that delete fails, `TableService` retries it on each tick until it works. A failed save is logged once (`WebPoker: ERROR saving table`) and the next change writes the whole table again. A finished hand is saved before anyone is paid: when that save fails no one is paid, the hand stays unsettled, no new hand is dealt, the table stays open (even with no one left at it) and the next tick makes one attempt at the save and then the payment, until the save works. If the server stops meanwhile, the stop's own save writes the finished hand and the next start pays it (see Reconciling with the bets in play).
- **Casino closed.** When `Casino.Enabled` is false no new hand starts and only leaving and watching are allowed.


## Game Flow Architecture

### 1. Game Creation Flow

```text
User Command → CasinoSlashModule → GameService → Game Factory → GameSession Creation → Discord Response
```

### 2. Player Action Flow

```text
Discord Interaction → CasinoSlashModule → GameService → GameSession → Game Logic → State Update → Discord Update
```

### 3. Game Completion Flow

```text
Game End Condition → GameService.EndGame() → Payout Calculation → CasinoService.UpdateUserTokens() → Statistics Update
```

## Key Design Patterns

### 1. Factory Pattern

- `GameService.GetGameInstance()` creates appropriate game types
- `GameService.CreateDiscordGameSession()` creates Discord wrappers

### 2. Template Method Pattern

- `ACasinoGame<T,U>` provides common game structure
- Specific games override abstract methods for custom logic

### 3. Strategy Pattern

- Different games implement `ICasinoGame` interface
- Allows runtime game type selection

### 4. Observer Pattern

- Game state changes trigger Discord UI updates
- Automatic AI and dealer action processing

## Extensibility

### Adding a New Game

1. **Create Game Logic**:

   *(Example: `Domain/Casino/Games/Cards/Blackjack/Blackjack.cs`)*
   - Define player action enum with `ButtonMetadata` attributes
   - Create player data class implementing `ICasinoGamePlayerData`
   - Implement game class extending `ACasinoGame<TPlayerData, TPlayerAction>`

2. **Create Discord Integration**:

   *(Example: `Domain/Casino/Discord/BlackjackDiscordGameSession.cs`)*
   - Implement Discord session class extending `DiscordGameSession<TGame>`
   - Override embed and component generation methods

3. **Register Game**:
   - Add to `CasinoGame` enum in `CasinoSlashModule.Games.cs`
   - Update factory methods in `GameService`

### Configuration

- Channel restrictions via `CasinoService.IsChannelAllowed()`
- Starting token amounts in `BotSettings.Casino.StartingTokens`
- Daily reward amounts and cooldowns
- Game-specific parameters (max players, betting limits)

## Error Handling and Logging

### Error Handling Strategy

- **User Errors**: Graceful handling with ephemeral Discord responses
- **System Errors**: Comprehensive logging with stack traces
- **Transaction Errors**: Rollback mechanisms and audit trails

### Logging Integration

- All significant actions logged via `ILoggingService`
- Separate logging for user actions vs system errors
- Transaction audit trail for compliance

## Security Considerations

### Token Security

- Server-side validation of all token operations
- Audit trail for all transactions
- Prevention of negative balances and invalid transfers

### Game Integrity

- Server-side game state management
- Action validation against current game state
- Prevention of duplicate actions and invalid moves
