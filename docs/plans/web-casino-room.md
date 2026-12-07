# #413 Web casino: a walkable 2D room, first prototype

Status: written and reviewed, waiting for the user's approval; next: #413.0, then #413.1.

## Goal

Members walk around a top-down casino room in the browser instead of picking games from a list, walk up to a slot machine or a blackjack table, press a key, and the game opens as a large dialog over the room; the whole casino looks like a web game. This plan is the prototype (your own avatar, walking, slots and solo blackjack); other players, emotes and the other games in the room come after it, still under #413.

## Acceptance criteria

- AC1 WHEN a member opens the casino and it is open, THE SYSTEM SHALL show the room instead of the lobby list: the layout and look of the `Room concept` board (walls, sign, 8 slot machines, 2 blackjack tables, plants), no other players, and the member's avatar (a circle with their Discord picture, and a tag with their name) standing at the start point; WHEN the picture cannot be loaded, a plain circle with the member's initial replaces it. WHEN the casino is closed, THE SYSTEM SHALL show the closed page as today. Check: screenshot at 1280 × 720 beside the picture of the board with `near` = Nothing; vitest on the layout data (the start is free, every spot's standing place can be reached from it, 8 machines and 2 tables), on the closed page and on a picture that fails to load.
- AC2 WHEN the member holds an arrow key or W, A, S, D (by key position, so ZQSD on an AZERTY keyboard), THE SYSTEM SHALL walk the avatar that way at the same speed in every direction, diagonals included, stopping at the walls, machines, tables and plants and sliding along them; WHEN the window loses focus, it SHALL stop; a time step of several seconds (a returning tab) SHALL NOT carry the avatar through anything. Check: unit tests of the walking step, a large time step included; headless real key presses, then a screenshot.
- AC3 WHEN the member clicks or taps the floor, THE SYSTEM SHALL walk the avatar there around the furniture; a spot inside furniture, the wall or a pocket the avatar cannot get to becomes the nearest spot it can reach. WHILE the button or finger stays down, the target follows the pointer; on release the avatar finishes walking to the last target; a cancelled press, or a release outside the window, ends the hold the same way; a movement key cancels the walk. Check: unit tests of the path search and the pointer rules; headless real mouse presses.
- AC4 WHEN the avatar stands within reach of a game spot (in front of a machine, on the seat side of a table), THE SYSTEM SHALL highlight the spot and show a prompt button above the avatar (`E` and `Play slots` or `Sit at blackjack`), and remove both when the avatar moves away; with two spots in reach it picks the nearer; WHEN nothing is in reach, E does nothing. Check: unit tests (reach, nearest) at the board's three `near` positions; screenshots of the three states beside the board pictures.
- AC5 WHEN the member presses E (once per press), or clicks, taps or activates the prompt, THE SYSTEM SHALL open that game in a dialog: the room dimmed behind it, the `Slots panel` board's gold frame and top bar (`Close`, `Esc`), today's slots or solo blackjack screen inside, working as it does now, with its bet and spin or deal controls visible without scrolling in a 1280 × 720 window (the game's stage shrinks to fit) and the rest scrolling inside the dialog, the bar staying put. The header stays above the dimmed room and usable (balance, daily claim, `Lobby`, toast). The dialog fills the area under the header with a margin; below 640 px wide or 500 px high it fills that area. Check: vitest for the dialog and the room page; headless: open each game against the stubbed hub, spin and deal, close; screenshots at 1280 × 720 and 390 × 844 with a dialog open and the balance visible, the frame beside the `Slots panel` picture.
- AC6 WHEN a dialog opens, THE SYSTEM SHALL clear the held keys and the walk target, make the room unreachable (`inert`: no keys, no pointer, no focus), stop drawing it and put the focus in the dialog. WHEN the member closes it (`Close`, Esc), THE SYSTEM SHALL destroy the screen inside, leave the avatar where it stood, return the focus to the room (to `Lobby` when the dialog was opened from it) and let the member walk again. A blackjack hand still open stays open on the server, as when the page is left today, and playing at a table again resumes it. Check: vitest (focus in and back, Esc, the screen destroyed once, keys ignored while open and cleared on open); headless: walk again after closing.
- AC7 WHEN the member clicks `Lobby` in the header, THE SYSTEM SHALL open the current lobby list (the five games and the Tokens tools) in the dialog; a game or tool opened from it, or from a spot, has its `← Lobby` button go back to the list. WHEN the page loads while the member sits at a table, THE SYSTEM SHALL open that game in the dialog, as it opens its screen today. Check: the updated cases of `src/app.test.ts` (each game and tool opens and returns; a reload resumes a table); headless.
- AC8 THE SYSTEM SHALL give every screen the boards' game look: a dark night-purple palette with gold frames, Pixelify Sans served from the site itself (the CSP allows no other font source) for all text except what the games' canvases draw, pixel-framed buttons, fields and panels with visible hover, pressed, disabled and keyboard-focus states. There is one theme: the light one goes. Interface colors come from the tokens in `src/style.css`; the room's picture colors live in one file. Key labels (`E`, `Esc`, the hint bar) show only on devices with a fine pointer. Check: screenshots (1280 × 720 and 390 × 844) of the room, a dialog with slots and with blackjack, the lobby list, a token screen and the login page, the header beside the `HUD (shared)` board picture, a 32-character name with emoji and CJK in the header and the tag, and each control state; the games' own scenes stay readable.
- AC9 WHEN both sides of the room's area are at least the room's size (1280 × 720), THE SYSTEM SHALL show the whole room scaled up to fit and centred; on an axis where the area is smaller it shows the room at 1:1 and follows the avatar, clamped at the room's edge; on an axis where the area is larger it centres the room and fills the rest with the page background. The area is the whole window with the header floating over the room's top (wall only) from 640 px wide, and what is left under the header (in the page flow) below it. A resize or a rotation applies the rule again. Below 640 px wide the hint bar is not shown. Check: headless at 1920 × 1080, 1366 × 650, 1280 × 720, 390 × 844 and 844 × 390.
- AC10 WHEN the room cannot start (no canvas support, its code fails to load or has not started after 15 seconds), THE SYSTEM SHALL show the lobby list in the page below the header with one line saying the room is unavailable; games open in the dialog as from `Lobby`. Check: vitest with a failing and a hanging room mount.
- AC11 The server, the hub and the games' rules are unchanged: `dotnet test` is untouched, client lint, tests and build pass, and the built page loads with no console or CSP error (font and avatar included). Check: commands; headless console check on the built files served with the CSP of `SecurityHeaders` added, since Vite's dev and preview servers send none.

## Design

- **Look: the project's canvas.** The look is the Claude Design canvas, page `Web casino #411` (<https://claude.ai/artifact/8Yn1iMfb2gACcHXaQQewYR>, private to the maintainer). Its note `What is binding` fixes top-down pixel art (night-purple walls, wine carpet, green felt, gold trim) and Pixelify Sans. Boards used: `Room concept` (room, prompt, hint bar), `HUD (shared)` (header), `Slots panel` (the dialog's frame and top bar). Their pictures and sources are made first (#413.0); every screenshot check puts the build beside the pictures. Differences this plan accepts: no other players on the floor; the header keeps today's status, daily button and logout and gains `Lobby`, restyled, but drops the brand (the sign says it, the board's HUD has none) and is not the board's single chip; the dialog is larger than the board's (a 24 px margin instead of 152 px at the sides: "almost the whole screen") and holds today's game screens, not the board's pixel panels, whose own `← Lobby` button stays on purpose (it leads to the list in the dialog); no joystick or Play button on phones; the avatar is a circle with the Discord picture (as the issue says), not the board's pixel figure, and its tag has no `(you)` while the member is alone; the games' canvases keep the system font.
- **Plain Phaser, not `@pierre/ecs`.** The client already draws its game scenes with Phaser, and the engine is a `file:` dependency on a folder outside this repository that CI, the Docker build and outside contributors do not have. One avatar and a few fixed pieces need no entity storage. Position, path and reach logic is pure TypeScript, so it can move to an engine later if the room grows.
- **Pieces** (new `src/room/` and `src/views/dialog.ts`, split as the games are):
  - `layout.ts`: the room as data from the board (1280 × 720, the wall band, 8 machines, 2 tables, plants, the start point on the carpet runner, the game spots with their reach and prompt text). `art.ts`: the bitmaps and their picture colors. Neither imports Phaser.
  - `walking.ts` (pure): one step of a circle against rectangles with sliding, a grid path search with straight-line smoothing, the spot in reach; the time step is capped.
  - `roomGame.ts`: the controller, like `slotsGame.ts`: the avatar, key and pointer intents, `update(dt)`, the spot in reach, `interact()`; it draws through a `RoomStage` and is tested with a fake stage.
  - `roomScene.ts`: the Phaser scene, loaded when the room starts: the room, the avatar, the highlight, the camera (rule in AC9). Phaser's own keyboard, mouse and touch input are off (`input.keyboard`, `input.mouse`, `input.touch`). The avatar picture loads through an `<img>` with CORS (`loader.imageLoadType: 'HTMLImageElement'` and `loader.crossOrigin: 'anonymous'`): Phaser's default XHR load is blocked by `connect-src`, while `img-src` allows Discord's CDN, and without CORS the picture would taint the WebGL texture. It is cut to a circle once. Colors come from the tokens `--color-bg`, `--color-surface`, `--color-border`, `--color-accent`, `--color-text`, which stay plain `#rrggbb` (the scenes read them with `HexStringToColor`, which answers black for `oklch()` or `color-mix()`); `document.fonts.load` runs before any canvas text is created.
  - `roomPage.ts`: the DOM around the canvas, like `slotsPage.ts`. It reads keys and pointer events itself: keys from `window` (arrows and WASD by `event.code`, `E` once per press, handled arrows `preventDefault`ed so the page never scrolls, ignored with a modifier, in a text field or while a dialog is open; releases always tracked; cleared on blur), the pointer from the canvas (`touch-action: none`). The prompt is a real button over the canvas (keyboard, touch and screen readers work), the canvas is `aria-hidden`, and `Lobby` is the keyboard and screen-reader route to every game. The hint bar, a loading line and the failure message live here; `mountStage` is replaceable. Positions set from code use `element.style.*`, never a `style` attribute: the CSP blocks it in the built page, while `npm run dev` sends no CSP and would hide the mistake. The hint shows WASD even on AZERTY, where the same keys read ZQSD; the arrows work everywhere.
  - `dialog.ts`: a custom frame, not `<dialog>.showModal()`, which would make the header unusable: `role="dialog"` labelled by the heading of what it holds, top bar with `Close` and `Esc`, focus in on open and back on close, content swappable (list ↔ game), no close on a click outside. It is a sibling of the room, so `inert` on the room leaves it alone.
  - `header.ts`: gains an optional `onLobby` (like `onClaim`): the `Lobby` button exists only when given. `app.ts`: gains `AppDeps.mountRoom` (a fake in tests, a failing one for AC10, since jsdom has no canvas); the header floats over the room (in flow below 640 px and on the closed page); spots and `Lobby` open the dialog; the screen held for the daily claim's `addTokens` is the one in the dialog; `resumeTable` opens its game in it.
- **Styling.** A rewrite of the tokens and base rules in `src/style.css` (one theme), so lobby, game, token and status screens follow without markup changes; the games' Phaser scenes already read the tokens. The game pages are built for a whole page (`.game-screen`, a 34 rem column whose stage alone is about 430 px tall), so rules scoped to the dialog cap the stage's height to what the dialog leaves; the games' own markup and scenes do not change. The pixel frame is the board's four-shadow border, defined once, with a `:focus-visible` style. The `color-pairs` check runs on the pairs that must be told apart: the highlighted spot against its surroundings, wall, carpet and felt, an enabled against a disabled button.
- **Font.** `@fontsource-variable/pixelify-sans` (OFL-1.1, the newest release the age gate allows; a new runtime dependency, approved by this plan). Its family is named `Pixelify Sans Variable` and gets a `system-ui` fallback. Its three woff2 files (5 to 12 KB) are over Vite's 4 KB inline limit, so they are emitted as files; check that the build has no `data:` font, which the CSP would block. Run `npm audit` after adding it.
- **Loading.** Phaser (about 1.4 MB, its own chunk) now loads at the start, not when a game opens: the header and a loading line show at once. The server sends static files as they are (no compression is configured in this repository), so that is 1.4 MB on a first visit; compressing them is not in this plan. Comments that say Phaser loads only when a game opens (`vite.config.ts`, `slotsPage.ts`, `blackjackPage.ts`) are corrected.
- **Starting values** (judged at the #413.1 gate and at the end, not criteria): walking speed 220 px/s, avatar about the board figure's height, reach about one avatar width, the dialog's 24 px margin, the 640 px and 500 px switches, the 15 s room timeout.
- **Not in this plan** (the rest of #413): other players on the floor and their positions over the hub, emotes, the shared tables as tables in the room (until then Poker, Blackjack tables and Rock Paper Scissors are in the `Lobby` list), the pixel panels of the `Slots panel` and `Blackjack panel` boards, the phone joystick and Play button, compressing static files.

## Checklist

Each item updates the docs it makes stale in its own commit; #413.4 checks them.

### #413.0 Board pictures (mechanical, before the run)

Done by the main session before `/run-plan`, since a run's agents may lack the artifact tools; not reviewed.

- [ ] Copy into a scratchpad folder the boards `CasinoRoom`, `CasinoHud` and `CasinoSlots` with what they import and the canvas runtime (`claude-design` skill, Board pictures). Render `Room concept` (`near` = Nothing, Slot machine, Blackjack table; no other players; 1280 × 720, and 390 × 844 with `phone`), `HUD (shared)` (1280 × 72, with and without `reconnecting`) and `Slots panel` (backdrop Room, 1280 × 720). Keep the board files with the pictures: they hold the room's numbers and bitmaps. Write the folder's path in the Status line; the implementer's and reviewer's briefs carry it. If a picture cannot be made, say so to the user before building.

Visible after: nothing.
Needs you: nothing.

### #413.1 Game look and static room

Depends on: #413.0.

- [ ] A reusable headless check (a Playwright script in the scratchpad) that fakes `/api/me`, the SignalR negotiation and the `/hub/casino` WebSocket, can add the CSP header to the built files, and takes screenshots; the later items reuse it.
- [ ] Add the font package; rewrite the tokens and base rules in `src/style.css`; restyle the header (floating over the room, `Lobby` button); correct the stale comments.
- [ ] `src/views/dialog.ts` with tests; `app.ts`: the room replaces the lobby page, `Lobby` and `showLobby` use the dialog, a reload resumes a table in it; update `src/app.test.ts` (clicks that select by position or reach the lobby directly), `src/appClaim.test.ts` and `src/views/header.test.ts`.
- [ ] `src/room/layout.ts`, `art.ts`, `roomScene.ts`, `roomPage.ts`: the static room with the avatar at the start point, the camera rules (AC9), the failure fallback (AC10).
- [ ] Lint, `tsc`, vitest, build, `npm audit`; the `color-pairs` check; screenshots beside the board pictures (AC1, AC8, AC9, AC11).

Visible after: every screen has the game look. The room replaces the lobby page with your avatar standing in it; the old list is behind the `Lobby` button, in a dialog.
Needs you: look at the room, the header and a game in the dialog (screenshots in the report, or run it locally) and approve the look or redirect it (stops the run).

### #413.2 Walking

Depends on: #413.1.

- [ ] `walking.ts` and `roomGame.ts` with tests (AC2, AC3): sliding, path search, a held pointer, a cancelled press, reset on blur, a large time step.
- [ ] Keys and pointer wired in `roomPage.ts`; avatar movement and camera follow in `roomScene.ts`.
- [ ] Headless: real key presses, clicks and a held press with screenshots; taps at 390 × 844.

Visible after: you walk around the room with the arrow keys, WASD, a click or a held press.
Needs you: walk around and say if the speed and the avatar's size feel right (at the end).

### #413.3 Playing from the room

Depends on: #413.2.

- [ ] Spots and reach; the prompt and the highlight (AC4); `interact()` from E and from the prompt; slots and solo blackjack open in the dialog; the room is `inert` and paused while it is open (`Game.pause()` and `resume()`); close returns the focus (AC5, AC6).
- [ ] Tests: reach at the board's three `near` positions, one open per E press, the dialog's focus and Esc, the room ignoring keys while it is open and clearing them on open. Headless: open each game, play one spin and one hand against the stubbed hub, close, check the room draws and walks again (two Phaser canvases lived side by side).

Visible after: slots and solo blackjack are playable from the room.
Needs you: nothing before the end.

### #413.4 Docs and final checks

Depends on: #413.3.

- [ ] Docs: `CasinoWeb/ClientApp/AGENTS.md` (layout, tokens and the picture-colors exception to "never hard-code a color", the font, the canvas URL), `docs/casino.md` (Web Casino: the room and its controls), `docs/features.md`, `CasinoWeb/README.md` (lobby wording).
- [ ] One review of the whole change against AC1–AC11; screenshots of the final build at 1920 × 1080, 1366 × 650, 1280 × 720, 390 × 844 and 844 × 390; the console and CSP check on the built files.
- [ ] After the user accepts it, a note on the canvas page that lists the deliberate differences (`claude-design` skill, Hand-off).

Visible after: nothing new; the docs match the room.
Needs you: run it locally (`dotnet run` in `CasinoWeb/`, `npm run dev` in `CasinoWeb/ClientApp/`; the server is unchanged), log in, walk, play slots and blackjack from the room, try a narrow window (at the end).
