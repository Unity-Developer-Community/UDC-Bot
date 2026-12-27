import type { Session } from '@/api';
import type { CasinoConnection } from '@/connection';
import type { DailyClaim, TableKind } from '@/protocol';
import type { RoomScreen, RoomScreenDeps } from '@/room/roomPage';
import type { DialogContent } from '@/views/dialog';

import { fetchSession, logout } from '@/api';
import { CasinoApi } from '@/casinoApi';
import { h } from '@/dom';
import { renderBlackjackScreen } from '@/games/blackjack/blackjackPage';
import { renderBlackjackTableScreen } from '@/games/blackjackTable/blackjackTablePage';
import { renderPokerScreen } from '@/games/poker/pokerPage';
import { renderRpsScreen } from '@/games/rps/rpsPage';
import { renderSlotsScreen } from '@/games/slots/slotsPage';
import { renderRoomScreen } from '@/room/roomPage';
import { loginUrl, resolveScreen } from '@/routes';
import { renderDialog } from '@/views/dialog';
import { renderGiftScreen } from '@/views/gift';
import { renderHeader } from '@/views/header';
import { renderHistoryScreen } from '@/views/history';
import { renderLeaderboardsScreen } from '@/views/leaderboards';
import { renderLobby } from '@/views/lobby';
import { statusPage } from '@/views/pages';
import { renderStatisticsScreen } from '@/views/statistics';

/** The screen that plays each game of the tables, for a reload that finds the member still seated. */
const TABLE_SCREENS: Partial<Record<TableKind, string>> = { blackjack: 'blackjack-tables', poker: 'poker', rockPaperScissors: 'rock-paper-scissors' };

/** The screen of a game or a token tool, as it sits in the dialog. */
interface OpenScreen {
  element: HTMLElement;
  /** Raises the bet limit of the games that have one, after a daily claim or a gift. */
  addTokens?: (tokens: number) => void;
  destroy: () => void;
}

export interface AppDeps {
  /** Started once the page is shown. Without one the games are not playable. */
  connection?: CasinoConnection;
  fetchFn?: typeof fetch;
  /** Starts the room, the page of an open casino. Replaceable in tests, where there is no canvas. */
  mountRoom?: (deps: RoomScreenDeps) => RoomScreen;
  /** Called when the login no longer holds; a full page load of the login so no state of the old session stays. */
  pathname?: string;
  goToLogin?: () => void;
  /** Called after a logout to go back to the start; a full page load so no state of the old player stays. */
  restart?: () => void;
}

export async function startApp(root: HTMLElement, deps: AppDeps = {}): Promise<void> {
  const fetchFn = deps.fetchFn ?? fetch;
  const pathname = deps.pathname ?? window.location.pathname;
  const restart = deps.restart ?? (() => window.location.assign('/'));
  const goToLogin = deps.goToLogin ?? (() => window.location.assign(loginUrl(pathname)));
  const show = (...nodes: Node[]): void => root.replaceChildren(...nodes);

  const retry = (): void => void startApp(root, deps);
  const failure = (): void => show(statusPage(
    'Something went wrong',
    'The casino could not be reached. Check your connection and try again.',
    { label: 'Try again', onClick: retry },
  ));

  let session: Session;
  // Only the two failure pages need no session, so they never wait for the server.
  const needsSession = pathname !== '/access-denied' && pathname !== '/login-failed';
  try {
    session = needsSession ? await fetchSession(fetchFn) : { kind: 'anonymous' };
  }
  catch {
    failure();
    return;
  }

  const login = { href: loginUrl(pathname), label: 'Log in with Discord' };
  switch (resolveScreen(pathname, session)) {
    case 'access-denied':
      show(statusPage('Access denied', 'Only members of the Unity Developer Community Discord server can play.', { href: '/', label: 'Back' }));
      return;
    case 'login-failed':
      show(statusPage('Login failed', 'The Discord login did not complete.', { ...login, label: 'Try again' }));
      return;
    case 'login':
      show(statusPage('UDC Casino', 'Log in with your Discord account to play. Only members of the Unity Developer Community server get in.', login));
      return;
    case 'closed':
    case 'lobby': {
      if (session.kind !== 'member')
        return;
      // Stops what the page runs before another page replaces it.
      let leavePage = (): void => {};
      const onLogout = (): void => {
        void logout(fetchFn).then(restart, () => {
          leavePage();
          failure();
        });
      };
      const { connection } = deps;
      // The game or token tool open in the dialog, when there is one.
      let screen: OpenScreen | undefined;
      // The claim button needs the hub, and a closed casino has no daily reward.
      const api = connection && session.me.casinoEnabled ? new CasinoApi(connection) : undefined;
      const onClaim = api
        ? async (): Promise<DailyClaim> => {
          const claim = await api.claimDailyReward();
          if (claim.status === 'ok')
            screen?.addTokens?.(claim.awarded);
          return claim;
        }
        : undefined;
      // A closed casino has no room and no lobby list to open.
      const header = renderHeader(session.me, onLogout, { onClaim, onLobby: session.me.casinoEnabled ? openLobby : undefined });
      // A gift reaches the page from another member: the tokens are added to what is shown, as for a claim, and the games' bet limits follow.
      api?.onBalanceChanged((change) => {
        if (change.gift) {
          header.addTokens(change.gift.amount);
          screen?.addTokens?.(change.gift.amount);
          header.showToast(`${change.gift.from} gifted you ${change.gift.amount.toLocaleString('en-US')} tokens`);
        }
        else {
          header.setBalance(change.balance);
        }
      });
      if (connection) {
        connection.onStatus(header.setStatus);
        header.setStatus(connection.status);
        connection.onSessionLost(goToLogin);
        void connection.start().then(resumeTable);
      }
      if (!session.me.casinoEnabled) {
        show(header.element, statusPage('Casino closed', 'The casino is closed right now. Come back later.'));
        return;
      }

      const screens: Record<string, typeof renderBlackjackScreen | typeof renderBlackjackTableScreen | typeof renderPokerScreen | typeof renderRpsScreen | typeof renderSlotsScreen> = {
        'blackjack': renderBlackjackScreen,
        'blackjack-tables': renderBlackjackTableScreen,
        'poker': renderPokerScreen,
        'rock-paper-scissors': renderRpsScreen,
        'slots': renderSlotsScreen,
      };
      const renderList = (): HTMLElement => renderLobby(new Set(api ? Object.keys(screens) : []), openGame, api ? openTool : undefined);

      // The room is the page of an open casino; the lobby list, the games and the token tools open in the dialog above it.
      const casino = h('div', { class: 'casino' });
      let room: RoomScreen | undefined;
      let roomFailed = false;
      // The page when the room cannot run: the same list, with the reason above it. Its games open in the dialog too.
      const unavailablePage = renderList();
      unavailablePage.prepend(h('p', { class: 'room-notice', role: 'status' }, 'The room is unavailable right now.'));
      const backdrop = (): HTMLElement => room?.element ?? unavailablePage;
      const dialog = renderDialog({
        // Opened without the `Lobby` button (a table resumed after a reload, a game from the unavailable page's own list): the focus goes to the room, or to `Lobby` when there is none.
        fallbackFocus: () => room?.element ?? header.lobbyButton,
        onClose: syncBackdrop,
        onOpen: syncBackdrop,
      });
      // What the dialog covers cannot be reached while it is open: no keys, no pointer, no focus.
      function syncBackdrop(): void {
        backdrop().toggleAttribute('inert', dialog.isOpen());
      }

      leavePage = () => {
        dialog.close();
        room?.destroy();
        room = undefined;
      };

      // The room may give up while `mountRoom` still runs, or long after it returned (it waits 15 seconds for its first frame).
      function roomUnavailable(): void {
        roomFailed = true;
        const failed = room;
        room = undefined;
        if (!failed)
          return;
        failed.element.replaceWith(unavailablePage);
        casino.classList.remove('casino--room');
        syncBackdrop();
        failed.destroy();
      }
      try {
        const mounted = (deps.mountRoom ?? renderRoomScreen)({ me: { avatarUrl: session.me.avatarUrl, name: session.me.name }, onUnavailable: roomUnavailable });
        if (roomFailed)
          mounted.destroy();
        else
          room = mounted;
      }
      catch {
        // No canvas, or the room's code failed: with no room, the list is the page (see `backdrop`).
      }
      if (room) {
        room.element.tabIndex = -1;
        casino.classList.add('casino--room');
      }
      casino.append(header.element, backdrop(), dialog.element);

      const lobbyContent = (): DialogContent => ({ destroy: () => {}, element: renderList() });
      // The `Lobby` button: the dialog opens on the list, and the focus comes back to the button when it closes.
      function openLobby(): void {
        screen = undefined;
        dialog.open(lobbyContent(), header.lobbyButton);
      }
      // `← Lobby`: the list takes the place of the game or tool in the open dialog.
      function showLobby(): void {
        screen = undefined;
        dialog.show(lobbyContent());
      }
      // At a table, `Leave table` is the only way out: a seat whose screen is gone would still be dealt in and bet.
      function lockScreen(locked: boolean): void {
        dialog.setLocked(locked);
        if (header.lobbyButton)
          header.lobbyButton.disabled = locked;
      }
      function showScreen(opened: OpenScreen): void {
        screen = opened;
        dialog.open({
          destroy() {
            lockScreen(false);
            opened.destroy();
            if (screen === opened)
              screen = undefined;
          },
          element: opened.element,
        });
      }
      function openTool(toolId: string): void {
        if (!api)
          return;
        const back = (): void => showLobby();
        let opened: { element: HTMLElement; destroy: () => void } | undefined;
        if (toolId === 'history') {
          opened = renderHistoryScreen({ api, onBack: back });
        }
        else if (toolId === 'statistics') {
          opened = renderStatisticsScreen({ api, onBack: back });
        }
        else if (toolId === 'leaderboards') {
          opened = renderLeaderboardsScreen({ api, onBack: back });
        }
        else if (toolId === 'gift') {
          opened = renderGiftScreen({
            api,
            onBack: back,
            onBalance: header.setBalance,
            onSent: (text) => {
              showLobby();
              header.showToast(text);
            },
          });
        }
        if (!opened)
          return;
        showScreen(opened);
      }
      function openGame(gameId: string): void {
        const render = screens[gameId];
        if (!render || !api)
          return;
        const opened: OpenScreen = render({
          api,
          onAtTable: (atTable: boolean) => {
            // A screen reports while it is being made too, and an answer can still reach one that is already closed.
            if (screen !== undefined && screen === opened)
              lockScreen(atTable);
          },
          onBack: showLobby,
          onBalance: header.setBalance,
        });
        showScreen(opened);
      }

      show(casino);
      // The dialog opens under the header, which grows when it wraps on a narrow window: the stylesheet takes its height from here.
      const measureHeader = (): void => {
        casino.style.setProperty('--header-height', `${header.element.getBoundingClientRect().height}px`);
      };
      measureHeader();
      if (typeof ResizeObserver !== 'undefined')
        new ResizeObserver(measureHeader).observe(header.element);

      // A reload goes back to the table the member still sits at, unless they have already opened a game or tool; a list alone gives way to it.
      const noScreenOpen = (): boolean => screen === undefined;
      async function resumeTable(): Promise<void> {
        if (!api || connection?.status !== 'connected' || !noScreenOpen())
          return;
        try {
          const state = await api.getState();
          const resumed = state.tables.table ? TABLE_SCREENS[state.tables.table.kind] : undefined;
          if (resumed !== undefined && noScreenOpen())
            openGame(resumed);
        }
        catch {
          // The lobby is still usable; the game's entry loads the table itself.
        }
      }
    }
  }
}
