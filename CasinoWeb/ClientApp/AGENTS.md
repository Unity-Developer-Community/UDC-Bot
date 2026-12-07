# AGENTS.md

The browser client of the web casino (`../README.md`): Vite + strict TypeScript, scaffolded with create-corniflex. The repository's `AGENTS.md` covers the rest of the project.

## Commands

- Dev server: `npm run dev` on `http://localhost:5080`. It proxies `/api`, `/hub`, `/login` and `/signin-discord` to Kestrel on `:5081` (`dotnet run` from `CasinoWeb/`), so the browser, the OAuth redirect URL and the casino's public origin are all `:5080`.
- Build: `npm run build` (`tsc -b`, then `vite build` into `../wwwroot`, gitignored, served by Kestrel in production).
- Lint: `npm run lint` / `npm run lint:fix`. Test: `npm test`.

Run lint, test and build before considering work done.

## Layout

- `src/main.ts`: entry point. `src/app.ts`: picks the screen from the URL and the session and renders it.
- `src/api.ts`: `/api/me` and `/api/logout`. `src/routes.ts`: pure screen selection and the login URL.
- `src/connection.ts`: the SignalR connection as a status (`connecting`, `connected`, `reconnecting`, `offline`) for the header, `invoke` for hub calls, `onReconnected` when the connection comes back after it was lost (not on the first connect), and `onSessionLost` when `/api/me` says the login is gone (the library hides the 401 of a failed negotiation). `app.ts` starts it and sends the player to `/login` on a lost session; without one the games are not playable.
- `src/protocol.ts`: the hub's wire types (mirror of `CasinoWeb/Hubs/HubModels.cs` and `TableHubModels.cs`) and the refusal codes. `src/casinoApi.ts`: the typed hub calls and the `TablesChanged` / `TableUpdated` pushes; a refused call becomes `CallRefusedError`.
- `src/games/slots/`: `slotsGame.ts` the controller (intents to the server, no game rules, tested with a fake stage and api), `slotsScene.ts` the Phaser machine (loaded lazily), `slotsPage.ts` the DOM around it, `reels.ts` the reel geometry, `art.ts` the pictures from `DiscordBot/Assets/slots`.
- `src/games/blackjack/`: the same split: `blackjackGame.ts` the controller, `blackjackScene.ts` the Phaser table (cards drawn in code, loaded lazily), `blackjackPage.ts` the DOM around it, `table.ts` the order cards are dealt and turned over. The server never sends the dealer's face-down card before the hand ends.
- `src/games/cards/`: what the card games share: `cardText.ts` card names and suit symbols for the text that repeats the table, `cardDrawing.ts` the Phaser card faces and theme tokens for the scenes.
- `src/games/tables/`: `tableGame.ts`, the controller every table game extends: the tables list of its game (`kind`), the seated table, the views the server pushes, no rules (what the player may do comes with each view; after a reconnect a watcher watches the table again and a seated player checks the seat still exists), the balance asked again at the end of a hand, and the words of the refusals; a game's subclass adds its moves through `callTable`.
- `src/games/poker/`: the same split for the poker tables: `pokerGame.ts` the controller (`TableGame` plus `act` and the result in words; tested with a fake api and stage), `pokerScene.ts` the Phaser table (seats around an oval, drawn again on every view; loaded lazily), `pokerPage.ts` the DOM around it (actions, raise amount, seats, cards and result in words, turn countdown ticking locally between views), `layout.ts` the seat geometry, `fixtures.ts` views for the tests. The server sends each member only their own hole cards; the views carry no balance, so the controller asks `GetState` again at the end of a hand.
- `src/games/blackjackTable/`: the Blackjack tables (lobby entry `Blackjack tables`), the same split as poker: `blackjackTableGame.ts` the controller (`TableGame` plus `act` for hit, stand and double down, and the hand in words), `blackjackTableScene.ts` the Phaser table (seats around an oval with `poker/layout.ts`, the dealer in the middle; the face-down card is drawn as a card back because the server never sends it before the dealer plays), `blackjackTablePage.ts` the DOM, which shares the poker page's `.poker-*` styles, `fixtures.ts` views for the tests. `src/views/tables.ts` lists the open tables of one game and opens one (poker words its stakes as blinds, the other games as one bet). The lobby list, `GetState` (`tables`: the presets per game, `TableKind`) and every view carry the game of a table; a controller keeps only the tables of its game and leaves a seated table of another game alone. A reload goes back to the seated table of a game with a screen (`app.ts`, `TABLE_SCREENS`, opens it once connected).
- `src/games/rps/`: the Rock Paper Scissors tables (lobby entry `Rock Paper Scissors`), with no canvas: `rpsGame.ts` the controller (`TableGame` plus `choose`, the result in words, and the member's own choice kept because the server shows nobody a choice before both have chosen, nor ever after a forfeit), `rpsPage.ts` the DOM (three choice buttons, both hands in words and symbols, seats, countdown; it shares the poker page's `.poker-*` styles), `fixtures.ts` views for the tests.
- `src/views/`: DOM rendering (`pages`, `header`, `lobby`, `tables`, and the token screens `gift`, `history`, `statistics` and `leaderboards` (`numbers.ts` signs and rounds the figures as Discord does), opened from the lobby's `Tokens` list; `refusal.ts` words a refused call). A gift that reaches the member arrives as `BalanceChanged`: `app.ts` adds the tokens to the header balance and shows a notice. `src/dom.ts`: element builder using `textContent` only, so nothing from the server is parsed as HTML.
- `/access-denied` and `/login-failed` are redirect targets of the server, which answers them with `index.html` and the failure status; the client draws the message.

## Conventions

- Colors come from the tokens in `src/style.css`; never hard-code one. State is never shown by color alone (the connection status has an icon and a word).
- Import from `@/…`; tests sit next to the source as `<name>.test.ts`.
- 2-space indent, single quotes, semicolons (ESLint, `@antfu/eslint-config`).
- The app name comes from `brand.json`.
