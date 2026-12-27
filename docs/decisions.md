# Decisions

Next ID: D16

## D1 Karma resets run in the bot, not in the database

`KarmaResetService` wakes hourly and resets weekly karma on Mondays, monthly karma on the 1st and yearly karma on January 1st. It records the last reset of each period in its own `karma_reset_meta` table and catches up missed resets at startup, so downtime never skips one.

Why: PostgreSQL has no built-in scheduler. `pg_cron` needs superuser rights and an extension that the containerized PostgreSQL does not ship.

Rejected: `pg_cron`.

## D2 Unquoted identifiers and signed integers in the schema

The DDL in `DatabaseService` never quotes identifiers, and properties mapped to columns use `int`/`long`, never `uint`/`ulong`.

Why: PostgreSQL lowercases unquoted names, and Insight.Database matches PascalCase properties to them case-insensitively; quoted names become case-sensitive and break that mapping. Npgsql rejects unsigned types (`DbType.UInt32 isn't supported`).

Rejected: quoted PascalCase column names; unsigned types carried over from the original MySQL schema.

## D3 Casino transaction types are stored as strings

The `transactiontype` column holds a readable string (`Game`, `Gift`, …) and `description` is plain `text`. `TokenTransaction.Kind` parses the string into the `TransactionKind` enum, defaulting to `Admin`; the enum is not named `TransactionType` because that name is the mapped string property.

Why: rows migrated from MySQL hold these strings, and some descriptions are plain text rather than JSON.

Rejected: an integer enum column; a `jsonb` description column.

## D4 Casino balances change only through single relative SQL statements

Every change to `casino_users.tokens` is one `UPDATE ... SET tokens = tokens + @delta ... RETURNING tokens` (or a conditional debit), never a read of the balance followed by a write of a total. Slots reserves its bet with a conditional debit before the spin.

Why: two token changes for one player at the same moment (a slots win and a table-game loss, two gifts, two `/daily` claims) each read the same starting balance, and the second write erased the first (#409). The row lock of a single statement serializes them with no application lock to keep in step across services.

Rejected: one per-user lock shared by every token-changing path (fragile: each new path must remember it, and it does not span bot instances); `SlotsService` keeps its per-user in-flight guard only for the hold-offer state and double clicks.

## D5 The web casino announces big wins through a webhook, not through the bot

`SlotsWinAnnouncer` posts a jackpot or rare slots win played on the web to the casino channel through a Discord webhook, with a static picture of the reels. The web casino still never holds the bot token, and big wins are the only thing it posts in Discord.

Why: a webhook needs one secret scoped to one channel and no running bot, so announcements do not depend on the bot being up.

Rejected: a table of web wins that the bot polls and posts (a schema change, and announcements depend on the bot running).

## D6 Unity releases come from the Release API and post on a cadence

`FeedService` reads releases from `services.api.unity.com/unity/editor/release/v1/releases` (one request per stream: LTS, Supported, Beta, Alpha) instead of the RSS feeds. LTS and Supported post at most once a day per LTS line, Beta weekly on Friday and Alpha weekly on Thursday, each digest merging the releases since the last post (day boundaries and the 12:00 UTC window are UTC). Only LTS and blog posts ping a role.

Why: the RSS items give every beta the same title (`Unity 6000.7.0 Beta`) and no `bN`, so betas were dropped as duplicates, and their description no longer holds release notes; the API gives the exact version, stream, date and notes URL. Beta and Alpha ship several times a week with notes of 300 to 500 KB, so a weekly digest keeps the channel readable without dropping a release.

Rejected: the RSS feeds with the notes link scraped from them (no exact version); one post per release for every stream (noise); pinging every stream (the roles would be muted). The API is public but not formally documented, so a failure logs a warning and the next check retries.

## D7 The startup report collects LoggingService's channel lines; services have no lifecycle interface

`StartupReport` takes every plain line `LoggingService` would post to bot-announcement between Ready and the end of startup (the startup report itself goes to `Channels.Startup`, bot-announcement when unset) and shows them in one edited card. Startup is done when the Ready handler has resolved its services and the steps it waits for (`Commands`, `Database`, `Slots art`) have ended, or after 60 s. Each step is registered with `BeginStep` before its `Task.Run` starts, so a step can't be missed.

Why: Discord.Net has no service-lifecycle events (only `Ready`, `Connected` and `Log`), and many services start implicitly: `CommandHandlingService` builds the modules, whose constructors resolve the services they inject. A Prepare/Start interface would touch every service and make that hidden order explicit, with the risk of missing gateway events if subscriptions move later.

Rejected: a Prepare/Start interface on every service; moving to `Microsoft.Extensions.Hosting` now. Hosted services (`IHostedService`/`BackgroundService`) are the idiomatic follow-up, starting with the loop services (Birthday, Reminder, KarmaReset, Welcome, Update, IntroductionWatcher), and would replace the manual cancellation handling in `Program.cs`.

## D8 The bot's GC conserves memory and runs without background collection

`DiscordBot.csproj` sets `System.GC.ConserveMemory` to 5 and `ConcurrentGarbageCollection` to false, so they go into the build's `runtimeconfig.json` for local runs, Docker and Kubernetes alike.

Why: the bot keeps about 35 MB of live objects, but after a spike the GC kept the memory committed. In a container with the production limits (768 MiB, half a CPU), the doc-index download spike left the bot at 532 MiB; with these settings it went back to 366 MiB, because the GC compacts and gives memory back when the heap is fragmented. With that download fixed, they still save about 15 MiB and cap what image renders and later downloads leave behind. At the bot's load, the extra pause time doesn't matter.

Rejected: Server GC (more memory, and the pod has half a CPU); `MALLOC_ARENA_MAX` (its gain could not be told apart from GC timing); `InvariantGlobalization` (at most 8 MB, and it changes culture-sensitive behaviour).

## D9 Log messages expire by their ID, without a list of what the bot posted

Logs have one retention period, 30 days (`LogRetention.Days`), for log messages in Discord and for log files. `LogSweeper` finds expired messages by asking Discord for the messages before a cutoff ID, because a message ID holds its creation time, and deletes the ones the bot wrote that aren't pinned. What a run leaves is kept in memory only, so the first run after a start reads each channel's whole history.

Why: it survives restarts without storing anything, and it also clears the cards posted before the feature existed, which a list would miss. Single deletes, because Discord's bulk delete refuses messages older than 14 days. It reads over REST because the gateway's message cache can have gaps after a reconnect.

Rejected: a JSON file or table of posted cards.

## D10 Leave dates have their own table, and one statement erases a member

`member_departures (userid, leftat)` holds when someone with stored data left. `IMemberDataRepo.EraseMember` is one SQL statement over all tables: it deletes the member's own rows and blanks their ID in the rows of others, including inside the JSON or text of `token_transactions.description`. A service that keeps member data outside the database implements `IMemberDataStore`. Anything new that is stored per member must be added to `EraseMember`, `StoredIds` and the export, or to a store. Profile card images are deleted once they are posted, so there is none to erase.

Why: a column in `users` would miss people who only have casino rows, and would change an existing production table. A single statement can't stop halfway. Other members keep their amounts and dates, because that history is theirs too.

Rejected: a `leftat` column in `users`; deleting both sides of a gift; keeping the ID in other members' rows.

## D11 Expiry works without the Server Members intent, and only an explicit answer counts as gone

When there is no complete member list, `MemberExpiry` asks Discord about stored IDs one at a time (Get Guild Member needs no privileged intent), with a limit per run and the last ID kept in `member_check_cursor`, so restarts don't always check the same people. `GuildMembershipSource` treats only HTTP 404 with code 10007 (unknown member) or 10013 (unknown user: no such account) as gone. Every erasure is preceded by such a lookup, even when the member list was complete.

Why: the privacy policy would be untrue exactly while Discord withholds the intent. Erasing can't be undone, and the gateway's list can be empty or behind after an outage. Discord.Net's own lookup returns null for every 404, so an unknown server would look like everyone left; the bot therefore calls the endpoint itself.

Rejected: trusting the member list alone; expiring people by inactivity.

## D12 The bot doesn't DM new members

A join gets the public welcome message only. The short rules and links that used to arrive by DM are behind `/welcome` and `!welcome`, and Discord's own Rules Screening is what a new member accepts before talking.

Why: Discord's Developer Policy forbids contacting users without their permission and names unsolicited DMs.

Rejected: a privacy notice by DM on join; a rules gate of the bot's own.

## D13 A new casino account can't gift for 30 days

`CasinoService.TransferTokens` refuses a gift while the sender's casino account (`casino_users.createdat`) is younger than `Casino.GiftMinAccountAgeDays` (30; 0 turns the limit off). Only the sender is checked, so gifts to new players work.

Why: `/privacy delete` removes the casino account, and the next casino command makes a new one with the starting tokens. Without the limit, deleting and starting again would give tokens to pass on as often as wanted. The new account has today's date, so the bot needs no memory of who deleted. `/admin casino reset` deletes every account, so gifting then stops for everyone for 30 days.

Left open: two people can still move tokens by losing a Rock Paper Scissors or poker game on purpose. It takes an accomplice and a game each time, for play tokens, and closing it would keep new players out of games with others.

Rejected: checking the age of the Discord account, which is old for someone who deletes and starts again; keeping a list of who deleted their data, even hashed.

## D14 The bot doesn't receive DMs

`GatewayAccess` doesn't ask for the `DirectMessages` intent, so Discord sends the bot nothing that members write to it. Sending a DM needs no intent: `!help`, `!rules`, `!welcome` and reminders still arrive.

Why: nothing needs what members write to the bot in private. The one thing lost is `!` commands typed in a DM. Slash commands are registered for the server, so they never worked there, and some message handlers assume the author is a server member.

## D15 Only public channels are copied elsewhere

The message audit records a deleted or edited message, or a deleted thread, and the image spam alert quotes a member's earlier message, only when `@everyone` can view the channel: an allow or deny for `@everyone` on the channel decides, else the role's server-wide View Channel. The chat of a voice or stage channel is only there for those who may connect, so for one `@everyone` must also have Connect, decided the same way. Discord copies a category's permissions into its channels, so the category isn't checked. A thread follows its parent, and a private thread is never public. A channel or parent that isn't found is not public. A complaint ticket stays out even if its permissions are open. The rule is `LogChannels.IsPublicChannel`.

Why: a copy is read by whoever can read the log channel and lasts as long as the log does, not as long as the channel's own audience. The cost: edits and deletions in staff channels are no longer recorded.

The quotes on an alert are only there for the moderator's decision, so a click on any of its buttons removes them. The spam guard itself still watches every channel, and its report shows the spam messages it removed wherever they were.

## D16 Temporary channels remember which channels, never which messages

The table `temporary_channels` holds the channel, its retention period and the bot's notice. `TemporaryChannelSweeper` finds old messages by asking Discord for those before a cutoff ID, as `LogSweeper` does (D9), so a run is one read of an almost empty channel, and the first run after a start needs no code of its own. For forums, `ForumExpiry` keeps in memory when a post was last active, only to avoid reading it again before it could expire.

Why: a list of messages in memory has gaps after a reconnect and would have to be rebuilt at every start anyway. The channels are in the database and not in the settings, because an administrator changes them with a command, without a deploy.

The notice is protected by its ID, not by its pin: Discord documents the Pin Messages permission for text channels, not for voice, and Discord.Net refuses to pin there. It says that old messages are deleted, but not after how long, so that nobody can time a message around it. Deletions get no audit card, because the audit would fill with messages that went as announced. The cost: what was deleted can't be looked up, so the retention period is also the time the staff have to act on a report.

An administrator's `/admin temporary clean` has no limit per run and works on all channels at the same time. Discord's limit on deleting messages older than two weeks is not in its documentation, but known as 30 per 2 minutes, counted per channel ([discord-api-docs#1295](https://github.com/discord/discord-api-docs/issues/1295)): more requests in one channel don't help, more channels at once do. It works in rounds of 100, so that messages that expire during a clean-up of many hours still go in time. The cost: while it runs, the bot's other single deletes in that channel can hit the same limit.

Rejected: extending `LogSweeper`, which only deletes the bot's own messages, one at a time, and keeps ID ranges for long log histories; a warning before a forum post expires, which would count as activity.
