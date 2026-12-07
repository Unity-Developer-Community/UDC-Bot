# CasinoWeb

The web front end of the UDC casino: a separate ASP.NET Core 8 process that signs members in with Discord and plays the casino games against the same PostgreSQL tables as the bot. It reuses the bot's services (`DiscordBot` project reference) and never holds the bot token; its only post in Discord is the big-win announcement, through a webhook.

## Local setup

1. **Settings file.** `CasinoWeb` reads the bot's `DiscordBot/Settings/Settings.json` (see `appsettings.Development.json`) and uses only `GuildId`, `DbConnectionString` and `Casino`. Start the database with `docker compose up db` as for the bot.
2. **Discord application.** In the [Discord developer portal](https://discord.com/developers/applications), open the bot's application, then OAuth2:
   - add the redirect URL `http://localhost:5080/signin-discord`;
   - copy the client ID and generate or reveal the client secret.
3. **Secrets**, from `CasinoWeb/`:

   ```bash
   dotnet user-secrets set Discord:ClientId <client id>
   dotnet user-secrets set Discord:ClientSecret <client secret>
   ```

   Optionally, to see big-win announcements locally, create a webhook on a test channel (channel settings, Integrations, Webhooks) and set it too; without it nothing is announced and the server logs so once at start:

   ```bash
   dotnet user-secrets set Casino:AnnouncementWebhookUrl <webhook url>
   ```

4. **Run** two processes, then open `http://localhost:5080`:
   - the server, from `CasinoWeb/`: `dotnet run` (listens on `http://localhost:5081`);
   - the client, from `CasinoWeb/ClientApp/`: `npm install` once, then `npm run dev` (listens on `http://localhost:5080` and proxies the API to the server). The Discord redirect URL, the cookie and the Origin check all use `:5080`, so browse there, not on `:5081`.
   - `GET /login` goes through Discord; a guild member lands back on `/` with a cookie and sees the lobby, anyone else lands on `/access-denied`.
   - `GET /api/me` answers with the logged-in member's name, avatar, balance and daily reward (its amount and the seconds until the next claim) (`401` without a login).
   - The games talk to the SignalR hub `/hub/casino` (`CasinoHub`): `GetState`, `SlotsSpin`, `SlotsToggleHold`, `SlotsRespin`, `BlackjackDeal`, `BlackjackAct`, `ClaimDailyReward`, for tokens `MembersSearch`, `GiftTokens`, `History`, `Statistics`, `TokenLeaderboard`, `GameLeaderboard`, and for the tables `TablesList`, `TableCreate(kind, stake)`, `TableWatch`, `TableUnwatch`, `TableSit`, `TableLeave`, `TableAddAi`, `TableRemoveAi`, `PokerAct`. Every call goes through `CasinoHubFilter`: for game actions the limit of 5 actions per second per player, then the membership recheck (the socket outlives the cookie), then the casino switch. The handshake refuses another site's `Origin`. The token calls are game actions too. `MembersSearch` lists casino accounts that have a `DisplayName` (written by the bot, `docs/casino.md`), so while the bot has not added that column yet the search is empty, a gift is refused and the history shows fallback titles, with one warning in the log. `GiftTokens` takes the recipient's ID as text and pushes `BalanceChanged` (`{balance, gift: {from, amount}}`) to the recipient's connections; `History(beforeId)` answers 20 rows and `hasMore`, newest first, below the given row ID. `Statistics` answers the member's results per game; `TokenLeaderboard` the top 15 balances and `GameLeaderboard(game)` the top 9 scores (`game` is `null` for all games or one of `Slots`, `Blackjack`, `Texas Hold'em`, `Rock Paper Scissors`, `Poker`, anything else is refused with `unknown-game`), each with the member's own row when outside the top and cached for a minute per filter. The table calls are game actions (rate limit and casino switch) except `TableWatch`, `TableUnwatch` and `TableLeave`, which stay allowed while the casino is closed.

Blackjack (`Games/WebBlackjackService`) keeps each player's open hand in memory, with its bet already taken from the balance, and saves it to `casino_web_games` (`blackjack:<handId>`: the deck order, the bet and the player's actions) after the deal and after every action, before a blackjack on the deal is paid; the save goes once the hand is paid. A restart keeps the hand: `GameRestorer` replays the save into the same hand id, cards, dealer card, remaining deck and bet, the idle timeout counts from the restore, and a hand whose bet in play is gone is dropped unpaid. `BlackjackSweeper` stands and settles a hand idle for `Casino.GameTimeoutMinutes`; on a graceful stop it makes the service refuse new deals and actions and wait for the ones under way, and gives nothing back. A slots hold offer is saved the same way (`slots-offer:<user>`, through `ISlotsHoldStore`), is restored with its held reels and expiry, and is spent once: spending it deletes the saved offer before the free respin is paid. The pages need no change after a restart: the hand and the offer keep their ids.

Every token a game takes from a balance (a poker blind, bet, call or raise, a blackjack bet or double down, a slots bet) is also written as the player's bet in play (`casino_web_stakes`, keyed `poker:<table>:<hand>`, `blackjack:<handId>` or `slots:<user>`) in the same database transaction (`Data/IWebCasinoStore`); paying or giving back deletes it in the transaction that moves the tokens. A crash therefore loses no bet: at start `GameRestorer` creates the casino's own tables (`casino_web_stakes` and `casino_web_games`; the bot owns every other table), restores the saved poker tables, blackjack hands and slots hold offers, gives every bet left in play that no restored game holds back to its balance and logs each as `CasinoStart: gave back N tokens to user U, game G`. No admin credit is needed. The one exception is a slots jackpot share claimed just before a crash, which is not recorded. If the database cannot be read at start, the casino does not start.

The poker tables (`Tables/`) are one `Table` per room, each behind its own gate, in memory in the one replica: a member sits at one table at a time, at most 20 tables are open, and every blind, bet and call is taken from the balance when it is made. `HubTableNotifier` pushes `TablesChanged` (the lobby rows) to every connection and `TableUpdated` (`{tableId, view}`, `view` null when the table closed or the member left it) to each seated member and watcher with that member's own view: hole cards are in a payload only for their owner, or for the hands still in at showdown. `GetState` carries the stakes presets, whether AI seats are allowed and the table the member sits at. A member's last connection dropping marks the seat away for 60 s (turns still time out); the first new connection brings it back. `TablesSweeper` moves the clocks every second and, on a graceful stop, has every table save itself once more. Each table is saved to `casino_web_games` after every change (`Data/GameSaves`, protected with the Data Protection keys), and a finished hand is saved before anyone is paid. A restart keeps the tables: `GameRestorer` rebuilds each one before the casino takes requests, replaying its running hand and checking it against the bets in play. Every seat starts away with the 60 s grace counted from the restore, the turn in progress has no deadline until its player connects, and the next hand is dealt 5 s after the restore to the players who are back. A running hand last saved more than 10 minutes earlier, or whose bets no longer match, is cancelled and its bets given back; a finished hand nobody was paid for is paid at the start; a saved table that cannot be read or replayed is dropped and its bets given back (`CasinoStart: ERROR dropped the saved game …`). A page that was only watching a table sends `TableWatch` again when its connection comes back.

The tables log with the prefix `WebPoker`: `took N tokens from user U, table T, hand H` for every blind, bet and call, then `settled …` (winnings credited, net recorded as a `Texas Hold'em` game transaction) or `gave back N tokens …` (a deal that could not be completed, or the surplus of an action a crash kept out of the save) per player. A `took` line with neither means the hand is still running or a restart cut it: the next start restores it (`WebPoker: restored table T …`), or cancels it and gives the tokens back (`table T, hand H cancelled at the restore`). A failed settlement logs `could not settle … owed N tokens` with the amount and leaves the bet in play for the next start to give back.

`npm run build` in `ClientApp/` writes the client to `CasinoWeb/wwwroot/` (gitignored), which the server serves; this is how it runs in production.

The production image is built from the repository root: `docker build -f CasinoWeb/Dockerfile .` (it builds the client, publishes the server and runs as a non-root user with `Casino__KeysPath=/keys`). It expects the bot's rendered `Settings.json` at `/app/Settings/` and a writable `/keys`. Deployment is described in `docs/deployment.md`.

## Settings

| Key (environment variable) | Meaning |
| --- | --- |
| `Casino__PublicOrigin` | The address players use, such as `https://casino.example.com` (no path). OAuth redirect URLs, cookies and the Origin check derive from it. |
| `Casino__BotSettingsPath` | The bot's `Settings.json`. Default `Settings/Settings.json`. |
| `Casino__KeysPath` | Folder for the Data Protection keys, so a restart keeps everyone logged in. Empty uses the framework default. The keys are not encrypted at rest: the folder must be private to the process. |
| `Casino__AnnouncementWebhookUrl` | The Discord webhook (`https://discord.com/api/webhooks/<id>/<token>`) on the channel where members play `/casino`, which announces jackpots and rare slots wins with a picture of the reels. It carries a token: keep it in a secret and out of logs. Required outside Development, where empty turns the announcements off; anything but a Discord webhook address stops the start. |
| `Casino__AssetsPath` | The bot's `Assets` folder, from which the announcement picture is drawn (`slots/` and `fonts/ConsolasBold.ttf`). Default `Assets`; the image holds a copy, and Development points at `../DiscordBot/Assets`. |
| `Casino__AllowAiSeats` | Lets a seated player add AI seats at a poker table (they check or call and never touch a balance). Tokens a human wins from them are created out of nothing, so it is `true` only in local Development and the dev environment; the server warns at start when it is on. Default `false`. |
| `Discord__ClientId`, `Discord__ClientSecret` | The bot's Discord application. |

## Tests

`dotnet test CasinoWeb.Tests` runs the game, hub and table tests without Discord or a database: Discord, the casino table, the bets in play, the slots balance and the dice are replaced by fakes, and a real SignalR client connects to the test server. The tests of the bets-in-play store (`PostgresWebCasinoStore`) start a temporary PostgreSQL with Testcontainers, so Docker must be running. The tests need the ASP.NET Core 8 runtime (`winget install Microsoft.DotNet.AspNetCore.8`): on a newer runtime only, JSON responses fail inside the test server.
