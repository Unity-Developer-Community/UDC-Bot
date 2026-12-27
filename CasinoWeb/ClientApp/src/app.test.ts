import { afterEach, describe, expect, it, vi } from 'vitest';

import type { Me } from '@/api';
import type { CasinoConnection, ConnectionStatus } from '@/connection';
import type { RoomScreenDeps } from '@/room/roomPage';

import { startApp } from '@/app';

const me: Me = { avatarUrl: 'https://cdn.example/a.png', balance: 12345, casinoEnabled: true, id: '1', name: 'Ada <b>' };

function serve(status: number, body?: unknown): typeof fetch {
  return async () => Promise.resolve(new Response(body === undefined ? null : JSON.stringify(body), { status }));
}

/** The real room needs a canvas, which jsdom has not: tests mount a stand-in that records how the app treats it. */
function fakeRoom() {
  const element = document.createElement('main');
  element.className = 'room';
  return { destroy: vi.fn(), element };
}

// The roots are in the document, so a focus can land on them.
async function render(deps: Parameters<typeof startApp>[1]) {
  const root = document.createElement('div');
  document.body.append(root);
  await startApp(root, { mountRoom: () => fakeRoom(), ...deps });
  return root;
}

/** Presses the header's `Lobby` button and returns the dialog it opens. */
function openLobby(root: HTMLElement): HTMLElement {
  root.querySelector<HTMLButtonElement>('[data-testid=lobby]')!.click();
  return root.querySelector<HTMLElement>('[role=dialog]')!;
}

function press(key: string): void {
  document.body.dispatchEvent(new KeyboardEvent('keydown', { bubbles: true, cancelable: true, key }));
}

function layer(root: HTMLElement): HTMLElement {
  return root.querySelector<HTMLElement>('.dialog-layer')!;
}

function buttonNamed(root: HTMLElement, name: string): HTMLButtonElement {
  return [...root.querySelectorAll('button')].find(button => button.textContent === name)!;
}

afterEach(() => {
  document.body.replaceChildren();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe('startApp', () => {
  it('offers the Discord login to someone not logged in', async () => {
    const root = await render({ fetchFn: serve(401), pathname: '/' });

    expect(root.querySelector('a')?.getAttribute('href')).toBe('/login?returnUrl=%2F');
  });

  it('shows the player and the room to a member', async () => {
    const root = await render({ fetchFn: serve(200, me), pathname: '/' });

    expect(root.querySelector('.player-name')?.textContent).toBe('Ada <b>');
    expect(root.querySelector('[data-testid=balance]')?.textContent).toBe('12,345 tokens');
    expect(root.querySelector('.player-name b')).toBeNull();
    expect(root.querySelector('img.avatar')?.getAttribute('src')).toBe(me.avatarUrl);
    expect(root.querySelector('.room')).not.toBeNull();
  });

  it('shows the room instead of the lobby list, under the header and before the hidden dialog', async () => {
    const mountRoom = vi.fn((_deps: RoomScreenDeps) => fakeRoom());

    const root = await render({ fetchFn: serve(200, me), mountRoom, pathname: '/' });

    const casino = root.querySelector('.casino')!;
    expect([...casino.children].map(child => child.className)).toEqual(['header', 'room', 'dialog-layer']);
    expect(casino.classList.contains('casino--room')).toBe(true);
    expect(root.querySelector('.lobby')).toBeNull();
    expect(root.querySelector('.game')).toBeNull();
    expect(layer(root).hidden).toBe(true);
    expect(root.querySelector('.room')?.getAttribute('tabindex')).toBe('-1');
    expect(mountRoom).toHaveBeenCalledTimes(1);
    const [roomDeps] = mountRoom.mock.calls[0]!;
    expect(roomDeps.me).toEqual({ avatarUrl: me.avatarUrl, name: me.name });
    expect(roomDeps.onUnavailable).toBeTypeOf('function');
  });

  it('opens the lobby entries in a dialog from the Lobby button', async () => {
    const root = await render({ fetchFn: serve(200, me), pathname: '/' });

    const dialog = openLobby(root);

    expect(layer(root).hidden).toBe(false);
    expect(dialog.getAttribute('aria-labelledby')).toBe(dialog.querySelector('h1')?.id);
    expect(dialog.querySelector('h1')?.textContent).toBe('Lobby');
    expect([...dialog.querySelectorAll('.game h2')].map(e => e.textContent)).toEqual(['Slots', 'Blackjack', 'Blackjack tables', 'Poker', 'Rock Paper Scissors']);
    expect(document.activeElement).toBe(dialog);
  });

  it('shows the daily button only when the casino is open and there is a connection', async () => {
    const connection = {
      invoke: vi.fn(async () => new Promise(() => {})),
      on: () => () => {},
      onSessionLost: () => () => {},
      onStatus: () => () => {},
      start: async () => Promise.resolve(),
      status: 'idle',
    } as unknown as CasinoConnection;
    const daily = { secondsUntilNext: 0, tokens: 100 };

    const open = await render({ connection, fetchFn: serve(200, { ...me, daily }), pathname: '/' });
    const offline = await render({ fetchFn: serve(200, { ...me, daily }), pathname: '/' });
    const closed = await render({ connection, fetchFn: serve(200, { ...me, balance: null, casinoEnabled: false, daily: null }), pathname: '/' });

    expect(open.querySelector('[data-testid=daily]')?.textContent).toBe('Claim 100 tokens');
    expect(offline.querySelector('[data-testid=daily]')).toBeNull();
    expect(closed.querySelector('[data-testid=daily]')).toBeNull();
  });

  it('claims through the hub and adds the tokens to the shown balance', async () => {
    const invoke = vi.fn(async () => Promise.resolve({ awarded: 100, balance: 99_999, daily: { secondsUntilNext: 86_400, tokens: 100 }, status: 'ok' }));
    const connection = {
      invoke,
      on: () => () => {},
      onSessionLost: () => () => {},
      onStatus: () => () => {},
      start: async () => Promise.resolve(),
      status: 'idle',
    } as unknown as CasinoConnection;
    const root = await render({ connection, fetchFn: serve(200, { ...me, daily: { secondsUntilNext: 0, tokens: 100 } }), pathname: '/' });

    root.querySelector<HTMLButtonElement>('[data-testid=daily]')!.click();
    await vi.waitFor(() => expect(root.querySelector('[data-testid=balance]')?.textContent).toBe('12,445 tokens'));

    expect(invoke).toHaveBeenCalledWith('ClaimDailyReward');
  });

  it('shows the closed page, with the header, and no room, Lobby button or dialog when the casino is closed', async () => {
    const mountRoom = vi.fn(() => fakeRoom());

    const root = await render({ fetchFn: serve(200, { ...me, balance: null, casinoEnabled: false }), mountRoom, pathname: '/' });

    expect(root.querySelector('main h1')?.textContent).toBe('Casino closed');
    expect(root.querySelector('.game')).toBeNull();
    expect(root.querySelector('.header')).not.toBeNull();
    expect(root.querySelector('.room, .casino, .dialog-layer, [role=dialog], [data-testid=lobby]')).toBeNull();
    expect(mountRoom).not.toHaveBeenCalled();
  });

  it('shows access denied without calling the server', async () => {
    const fetchFn = vi.fn(serve(500));

    const root = await render({ fetchFn, pathname: '/access-denied' });

    expect(root.querySelector('h1')?.textContent).toBe('Access denied');
    expect(fetchFn).not.toHaveBeenCalled();
  });

  it('shows login failed with a way to retry', async () => {
    const root = await render({ fetchFn: serve(500), pathname: '/login-failed' });

    expect(root.querySelector('h1')?.textContent).toBe('Login failed');
    expect(root.querySelector('a')?.getAttribute('href')).toBe('/login?returnUrl=%2F');
  });

  it('offers a retry when the server cannot be reached', async () => {
    const root = await render({ fetchFn: serve(500), pathname: '/' });

    expect(root.querySelector('h1')?.textContent).toBe('Something went wrong');
    expect(root.querySelector('button')?.textContent).toBe('Try again');
  });

  it('logs out and restarts', async () => {
    const restart = vi.fn();
    const fetchFn = vi.fn(async (input: RequestInfo | URL) =>
      Promise.resolve(String(input).endsWith('/logout') ? new Response(null, { status: 204 }) : new Response(JSON.stringify(me))),
    ) as unknown as typeof fetch;
    const root = await render({ fetchFn, pathname: '/', restart });

    buttonNamed(root, 'Log out').click();
    await vi.waitFor(() => expect(restart).toHaveBeenCalled());

    expect(fetchFn).toHaveBeenCalledWith('/api/logout', { method: 'POST' });
  });

  it('lets go of the room and the open dialog when a failed logout replaces the page', async () => {
    const room = fakeRoom();
    const fetchFn = vi.fn(async (input: RequestInfo | URL) =>
      String(input).endsWith('/logout') ? Promise.reject(new Error('offline')) : Promise.resolve(new Response(JSON.stringify(me))),
    ) as unknown as typeof fetch;
    const root = await render({ fetchFn, mountRoom: () => room, pathname: '/' });
    const dialogLayer = layer(root);
    openLobby(root);

    buttonNamed(root, 'Log out').click();
    await vi.waitFor(() => expect(root.querySelector('h1')?.textContent).toBe('Something went wrong'));

    expect(room.destroy).toHaveBeenCalledTimes(1);
    expect(dialogLayer.hidden).toBe(true);
  });

  it('shows the connection status in the header', async () => {
    let listener: (status: ConnectionStatus) => void = () => {};
    const start = vi.fn(async () => Promise.resolve());
    const connection = {
      status: 'idle',
      on: () => () => {},
      onSessionLost: () => () => {},
      onStatus: (l: (status: ConnectionStatus) => void) => {
        listener = l;
        return () => {};
      },
      start,
    } as unknown as CasinoConnection;
    const root = await render({ connection, fetchFn: serve(200, me), pathname: '/' });
    const status = root.querySelector<HTMLElement>('.status')!;
    expect(status.hidden).toBe(true);

    listener('reconnecting');

    expect(status.hidden).toBe(false);
    expect(status.textContent).toContain('Reconnecting');
    expect(start).toHaveBeenCalled();
  });

  it('marks every game as coming soon while there is no connection to play over', async () => {
    const root = await render({ fetchFn: serve(200, me), pathname: '/' });

    const dialog = openLobby(root);

    expect([...dialog.querySelectorAll('.game button')].map(b => b.textContent)).toEqual(['Coming soon', 'Coming soon', 'Coming soon', 'Coming soon', 'Coming soon']);
  });

  describe('the dialog', () => {
    const connection = {
      invoke: vi.fn(async () => new Promise(() => {})),
      on: () => () => {},
      onSessionLost: () => () => {},
      onStatus: () => () => {},
      start: async () => Promise.resolve(),
      status: 'idle',
    } as unknown as CasinoConnection;

    it('opens each game from the lobby and returns to it', async () => {
      const root = await render({ connection, fetchFn: serve(200, me), pathname: '/' });
      const dialog = openLobby(root);

      dialog.querySelector<HTMLButtonElement>('[data-game=slots] button')!.click();
      expect(dialog.querySelector('.game-screen h1')?.textContent).toBe('Slots');
      expect(dialog.getAttribute('aria-labelledby')).toBe(dialog.querySelector('h1')?.id);
      expect(root.querySelector('.header')).not.toBeNull();

      dialog.querySelector<HTMLButtonElement>('.game-bar button')!.click();
      expect(dialog.querySelector('.lobby')).not.toBeNull();
      expect(dialog.querySelector('.game-screen')).toBeNull();

      dialog.querySelector<HTMLButtonElement>('[data-game=blackjack] button')!.click();
      expect(dialog.querySelector('.game-screen h1')?.textContent).toBe('Blackjack');
      dialog.querySelector<HTMLButtonElement>('.game-bar button')!.click();
      expect(dialog.querySelector('.lobby')).not.toBeNull();
      expect(layer(root).hidden).toBe(false);
    });

    it('goes back to the room with the focus on Lobby when Close is pressed', async () => {
      const root = await render({ connection, fetchFn: serve(200, me), pathname: '/' });
      const dialog = openLobby(root);
      dialog.querySelector<HTMLButtonElement>('[data-game=slots] button')!.click();

      root.querySelector<HTMLButtonElement>('.dialog-close')!.click();

      expect(layer(root).hidden).toBe(true);
      expect(root.querySelector('.game-screen')).toBeNull();
      expect(root.querySelector('.room')).not.toBeNull();
      expect(document.activeElement).toBe(root.querySelector('[data-testid=lobby]'));
    });

    it('goes back to the room with the focus on Lobby when Escape is pressed', async () => {
      const root = await render({ connection, fetchFn: serve(200, me), pathname: '/' });
      openLobby(root);

      press('Escape');

      expect(layer(root).hidden).toBe(true);
      expect(document.activeElement).toBe(root.querySelector('[data-testid=lobby]'));
    });

    it('shows the list again when Lobby is pressed with a game open, and opens again after a close', async () => {
      const root = await render({ connection, fetchFn: serve(200, me), pathname: '/' });
      const dialog = openLobby(root);
      dialog.querySelector<HTMLButtonElement>('[data-game=slots] button')!.click();

      root.querySelector<HTMLButtonElement>('[data-testid=lobby]')!.click();
      expect(dialog.querySelector('.game-screen')).toBeNull();
      expect(dialog.querySelector('.lobby')).not.toBeNull();

      press('Escape');
      openLobby(root);
      expect(layer(root).hidden).toBe(false);
      expect(dialog.querySelectorAll('.lobby')).toHaveLength(1);
    });

    it('makes the room unreachable while it is open', async () => {
      const room = fakeRoom();
      const root = await render({ connection, fetchFn: serve(200, me), mountRoom: () => room, pathname: '/' });
      expect(room.element.hasAttribute('inert')).toBe(false);

      openLobby(root);
      expect(room.element.hasAttribute('inert')).toBe(true);
      expect(root.querySelector('.header')?.hasAttribute('inert')).toBe(false);
      expect(layer(root).hasAttribute('inert')).toBe(false);

      press('Escape');
      expect(room.element.hasAttribute('inert')).toBe(false);
    });

    it('gives the focus to the room when the Lobby button that opened the dialog is gone', async () => {
      const room = fakeRoom();
      const root = await render({ connection, fetchFn: serve(200, me), mountRoom: () => room, pathname: '/' });
      openLobby(root);
      root.querySelector<HTMLElement>('[data-testid=lobby]')!.remove();

      press('Escape');

      expect(document.activeElement).toBe(room.element);
    });
  });

  describe('the header height', () => {
    it('is given to the stylesheet at the start and whenever the header resizes', async () => {
      let resized: () => void = () => {};
      const observe = vi.fn();
      vi.stubGlobal('ResizeObserver', class {
        constructor(callback: () => void) {
          resized = callback;
        }

        observe = observe;
      });
      let height = 64;
      vi.spyOn(Element.prototype, 'getBoundingClientRect').mockImplementation(() => ({ height }) as DOMRect);

      const root = await render({ fetchFn: serve(200, me), pathname: '/' });
      const casino = root.querySelector<HTMLElement>('.casino')!;
      expect(casino.style.getPropertyValue('--header-height')).toBe('64px');
      expect(observe).toHaveBeenCalledExactlyOnceWith(root.querySelector('.header'));

      height = 148;
      resized();

      expect(casino.style.getPropertyValue('--header-height')).toBe('148px');
    });
  });

  describe('blackjack tables', () => {
    const stakes = { bigBlind: 10, maxCommit: 20, minBalance: 10, smallBlind: 0 };
    const state = (table: unknown) => ({ balance: 500, blackjack: { hand: null, minBet: 1 }, casinoEnabled: true, slots: {}, tables: { allowAiSeats: false, kinds: [{ kind: 'blackjack', stakes: [stakes] }], table } });
    const seated = { blackjackHand: null, hand: null, handRunning: false, id: 4, kind: 'blackjack', maxSeats: 6, mySeat: 0, nextHandSecondsLeft: null, rpsHand: null, seats: [{ away: false, isAi: false, name: 'Ada', seat: 0 }], stakes, turnSeat: null, turnSecondsLeft: null };

    function tablesConnection(table: unknown, start: () => Promise<void> = async () => Promise.resolve()) {
      return {
        invoke: vi.fn(async (method: string) => Promise.resolve(method === 'GetState' ? state(table) : [])),
        on: () => () => {},
        onReconnected: () => () => {},
        onSessionLost: () => () => {},
        onStatus: () => () => {},
        start,
        status: 'connected',
      } as unknown as CasinoConnection;
    }

    it('opens Blackjack tables from the lobby and returns to it', async () => {
      const root = await render({ connection: tablesConnection(null), fetchFn: serve(200, me), pathname: '/' });
      const dialog = openLobby(root);

      dialog.querySelector<HTMLButtonElement>('[data-game=blackjack-tables] button')!.click();
      expect(dialog.querySelector('.game-screen h1')?.textContent).toBe('Blackjack tables');
      await vi.waitFor(() => expect(dialog.querySelector('.tables-view')).not.toBeNull());
      dialog.querySelector<HTMLButtonElement>('.game-bar button')!.click();

      expect(dialog.querySelector('.lobby')).not.toBeNull();
    });

    it('goes back to the blackjack table the member still sits at after a reload, in the dialog', async () => {
      const root = await render({ connection: tablesConnection(seated), fetchFn: serve(200, me), pathname: '/' });

      await vi.waitFor(() => expect(root.querySelector('[role=dialog] .game-screen h1')?.textContent).toBe('Blackjack tables'));
      await vi.waitFor(() => expect(root.querySelector('[data-testid=info]')?.textContent).toBe('Table 4 · Bet 10'));
      expect(layer(root).hidden).toBe(false);
      expect(root.querySelector('.room')?.hasAttribute('inert')).toBe(true);
    });

    it('opens Rock Paper Scissors from the lobby and returns to it', async () => {
      const root = await render({ connection: tablesConnection(null), fetchFn: serve(200, me), pathname: '/' });
      const dialog = openLobby(root);

      dialog.querySelector<HTMLButtonElement>('[data-game=rock-paper-scissors] button')!.click();
      expect(dialog.querySelector('.game-screen h1')?.textContent).toBe('Rock Paper Scissors');
      await vi.waitFor(() => expect(dialog.querySelector('.tables-view')).not.toBeNull());
      dialog.querySelector<HTMLButtonElement>('.game-bar button')!.click();

      expect(dialog.querySelector('.lobby')).not.toBeNull();
    });

    it('goes back to the Rock Paper Scissors table the member still sits at after a reload, in the dialog', async () => {
      const table = { ...seated, kind: 'rockPaperScissors', maxSeats: 2 };
      const root = await render({ connection: tablesConnection(table), fetchFn: serve(200, me), pathname: '/' });

      await vi.waitFor(() => expect(root.querySelector('[role=dialog] .game-screen h1')?.textContent).toBe('Rock Paper Scissors'));
    });

    it.each([
      ['blackjack', 'Leave table', 0],
      ['poker', 'Leave table', 0],
      ['rockPaperScissors', 'Leave table', 0],
      ['blackjack', 'Stop watching', null],
    ])('keeps a %s table on screen until "%s" is pressed', async (kind, leave, mySeat) => {
      const root = await render({ connection: tablesConnection({ ...seated, kind, mySeat }), fetchFn: serve(200, me), pathname: '/' });
      await vi.waitFor(() => expect(buttonNamed(root, leave)?.hidden).toBe(false));
      const close = root.querySelector<HTMLButtonElement>('.dialog-close')!;
      const lobby = root.querySelector<HTMLButtonElement>('[data-testid=lobby]')!;

      press('Escape');

      expect(layer(root).hidden).toBe(false);
      expect(buttonNamed(root, leave)).toBeDefined();
      expect([close.disabled, lobby.disabled]).toEqual([true, true]);

      buttonNamed(root, leave).click();
      await vi.waitFor(() => expect([close.disabled, lobby.disabled]).toEqual([false, false]));
      press('Escape');

      expect(layer(root).hidden).toBe(true);
    });

    it('does not lock the dialog for a table screen that closed before its table arrived', async () => {
      let answer: (value: unknown) => void = () => {};
      const connection = tablesConnection(null);
      const root = await render({ connection, fetchFn: serve(200, me), pathname: '/' });
      await new Promise(resolve => setTimeout(resolve, 0));
      connection.invoke = async () => new Promise((resolve) => {
        answer = resolve as (value: unknown) => void;
      });
      openLobby(root).querySelector<HTMLButtonElement>('[data-game=blackjack-tables] button')!.click();
      press('Escape');

      answer(state(seated));
      await new Promise(resolve => setTimeout(resolve, 0));

      expect(root.querySelector<HTMLButtonElement>('[data-testid=lobby]')!.disabled).toBe(false);
      openLobby(root);
      press('Escape');
      expect(layer(root).hidden).toBe(true);
    });

    it('returns the focus to the room, not to Lobby, when a resumed table is closed, once the room is reachable again', async () => {
      const room = fakeRoom();
      const inertWhenFocused: boolean[] = [];
      room.element.addEventListener('focus', () => inertWhenFocused.push(room.element.hasAttribute('inert')));
      const root = await render({ connection: tablesConnection(seated), fetchFn: serve(200, me), mountRoom: () => room, pathname: '/' });
      await vi.waitFor(() => expect(buttonNamed(root, 'Leave table')?.hidden).toBe(false));
      buttonNamed(root, 'Leave table').click();
      await vi.waitFor(() => expect(buttonNamed(root, 'Leave table').hidden).toBe(true));

      press('Escape');

      expect(layer(root).hidden).toBe(true);
      expect(document.activeElement).toBe(room.element);
      expect(inertWhenFocused).toEqual([false]);
    });

    it('replaces the list with the resumed table when the dialog shows only the list', async () => {
      let connected: () => void = () => {};
      const start = new Promise<void>((resolve) => {
        connected = resolve;
      });
      const root = await render({ connection: tablesConnection(seated, async () => start), fetchFn: serve(200, me), pathname: '/' });
      const dialog = openLobby(root);
      expect(dialog.querySelector('.lobby')).not.toBeNull();

      connected();

      await vi.waitFor(() => expect(dialog.querySelector('.game-screen h1')?.textContent).toBe('Blackjack tables'));
      expect(dialog.querySelector('.lobby')).toBeNull();
    });

    it('leaves a game the member already opened alone', async () => {
      let connected: () => void = () => {};
      const start = new Promise<void>((resolve) => {
        connected = resolve;
      });
      const root = await render({ connection: tablesConnection(seated, async () => start), fetchFn: serve(200, me), pathname: '/' });
      const dialog = openLobby(root);
      dialog.querySelector<HTMLButtonElement>('[data-game=poker] button')!.click();

      connected();
      // Nothing is left to wait for: the reload check gives up at once, so let the promises it hangs on settle.
      await new Promise(resolve => setTimeout(resolve, 0));

      expect(dialog.querySelector('.game-screen h1')?.textContent).toBe('Poker');
    });
  });

  describe('token tools', () => {
    function toolConnection(invoke: (method: string, ...args: unknown[]) => Promise<unknown>) {
      const handlers = new Map<string, (...args: unknown[]) => void>();
      const invokeMock = vi.fn(invoke);
      const connection = {
        invoke: invokeMock,
        on: (method: string, handler: (...args: unknown[]) => void) => {
          handlers.set(method, handler);
          return () => handlers.delete(method);
        },
        onSessionLost: () => () => {},
        onStatus: () => () => {},
        start: async () => Promise.resolve(),
        status: 'idle',
      } as unknown as CasinoConnection;
      return { connection, invoke: invokeMock, push: (method: string, ...args: unknown[]) => handlers.get(method)?.(...args) };
    }

    it('lists History, Statistics, Leaderboards and Gift under Tokens only when there is a connection', async () => {
      const { connection } = toolConnection(async () => new Promise(() => {}));

      const connected = openLobby(await render({ connection, fetchFn: serve(200, me), pathname: '/' }));
      const offline = openLobby(await render({ fetchFn: serve(200, me), pathname: '/' }));

      expect([...connected.querySelectorAll('.tool h3')].map(e => e.textContent)).toEqual(['History', 'Statistics', 'Leaderboards', 'Gift']);
      expect(offline.querySelector('.tool')).toBeNull();
    });

    it('opens History and Gift from the lobby and returns to it', async () => {
      const { connection } = toolConnection(async () => Promise.resolve({ hasMore: false, rows: [] }));
      const dialog = openLobby(await render({ connection, fetchFn: serve(200, me), pathname: '/' }));

      dialog.querySelector<HTMLButtonElement>('[data-tool=history] button')!.click();
      expect(dialog.querySelector('.game-screen h1')?.textContent).toBe('History');
      dialog.querySelector<HTMLButtonElement>('.game-bar button')!.click();
      expect(dialog.querySelector('.lobby')).not.toBeNull();

      dialog.querySelector<HTMLButtonElement>('[data-tool=gift] button')!.click();
      expect(dialog.querySelector('.game-screen h1')?.textContent).toBe('Gift tokens');
      dialog.querySelector<HTMLButtonElement>('.game-bar button')!.click();
      expect(dialog.querySelector('.lobby')).not.toBeNull();
    });

    it('opens Statistics and Leaderboards from the lobby and returns to it', async () => {
      const { connection, invoke } = toolConnection(async (method) => {
        if (method === 'Statistics')
          return Promise.resolve([]);
        return Promise.resolve({ top: [], totalPlayers: 0, you: null });
      });
      const dialog = openLobby(await render({ connection, fetchFn: serve(200, me), pathname: '/' }));

      dialog.querySelector<HTMLButtonElement>('[data-tool=statistics] button')!.click();
      expect(dialog.querySelector('.game-screen h1')?.textContent).toBe('Statistics');
      dialog.querySelector<HTMLButtonElement>('.game-bar button')!.click();
      expect(dialog.querySelector('.lobby')).not.toBeNull();

      dialog.querySelector<HTMLButtonElement>('[data-tool=leaderboards] button')!.click();
      expect(dialog.querySelector('.game-screen h1')?.textContent).toBe('Leaderboards');
      expect(invoke).toHaveBeenCalledWith('TokenLeaderboard');
      expect(invoke).toHaveBeenCalledWith('GameLeaderboard', null);
      dialog.querySelector<HTMLButtonElement>('.game-bar button')!.click();
      expect(dialog.querySelector('.lobby')).not.toBeNull();
    });

    it('adds a received gift to the header balance and says who sent it', async () => {
      const { connection, push } = toolConnection(async () => new Promise(() => {}));
      const root = await render({ connection, fetchFn: serve(200, me), pathname: '/' });

      push('BalanceChanged', { balance: 12_445, gift: { amount: 100, from: 'Grace' } });

      expect(root.querySelector('[data-testid=balance]')?.textContent).toBe('12,445 tokens');
      expect(root.querySelector('[data-testid=toast]')?.textContent).toBe('Grace gifted you 100 tokens');
      expect(root.querySelector<HTMLElement>('[data-testid=toast]')?.hidden).toBe(false);
    });

    it('shows the pushed balance when no gift comes with it', async () => {
      const { connection, push } = toolConnection(async () => new Promise(() => {}));
      const root = await render({ connection, fetchFn: serve(200, me), pathname: '/' });

      push('BalanceChanged', { balance: 500, gift: null });

      expect(root.querySelector('[data-testid=balance]')?.textContent).toBe('500 tokens');
    });

    it('goes back to the lobby with a notice and the new balance after a gift is sent', async () => {
      const { connection } = toolConnection(async (method) => {
        if (method === 'MembersSearch')
          return Promise.resolve([{ id: '2', name: 'Bob' }]);
        return Promise.resolve({ balance: 11_000, recipientName: 'Bob', status: 'ok' });
      });
      const root = await render({ connection, fetchFn: serve(200, me), pathname: '/' });
      openLobby(root).querySelector<HTMLButtonElement>('[data-tool=gift] button')!.click();
      const recipient = root.querySelector<HTMLInputElement>('[data-testid=recipient]')!;
      recipient.value = 'bob';
      recipient.dispatchEvent(new Event('input'));
      await vi.waitFor(() => expect(root.querySelector('.members button')).not.toBeNull());
      root.querySelector<HTMLButtonElement>('.members button')!.click();
      const amount = root.querySelector<HTMLInputElement>('[data-testid=amount]')!;
      amount.value = '1345';
      amount.dispatchEvent(new Event('input'));

      root.querySelector<HTMLFormElement>('.gift-form')!.requestSubmit();

      await vi.waitFor(() => expect(root.querySelector('[role=dialog] .lobby')).not.toBeNull());
      expect(root.querySelector('[data-testid=balance]')?.textContent).toBe('11,000 tokens');
      expect(root.querySelector('[data-testid=toast]')?.textContent).toBe('You gifted 1,345 tokens to Bob.');
    });
  });

  describe('when the room is unavailable', () => {
    const connection = {
      invoke: vi.fn(async () => new Promise(() => {})),
      on: () => () => {},
      onSessionLost: () => () => {},
      onStatus: () => () => {},
      start: async () => Promise.resolve(),
      status: 'idle',
    } as unknown as CasinoConnection;
    const line = 'The room is unavailable right now.';

    /** The list the page shows below the header: a child of the app's root element, not of the dialog. */
    function page(root: HTMLElement): HTMLElement | null {
      return root.querySelector<HTMLElement>('.casino > .lobby');
    }

    it('shows the lobby list in the page with one line saying so when the room cannot start', async () => {
      const mountRoom = vi.fn((_deps: RoomScreenDeps): never => {
        throw new Error('no canvas');
      });

      const root = await render({ connection, fetchFn: serve(200, me), mountRoom, pathname: '/' });

      expect(root.querySelector('.room')).toBeNull();
      expect(root.querySelector('.casino')?.classList.contains('casino--room')).toBe(false);
      expect([...root.querySelectorAll('.room-notice')].map(e => e.textContent)).toEqual([line]);
      expect(page(root)?.firstElementChild?.textContent).toBe(line);
      expect([...page(root)!.querySelectorAll('.game h2')].map(e => e.textContent)).toEqual(['Slots', 'Blackjack', 'Blackjack tables', 'Poker', 'Rock Paper Scissors']);
      expect([...page(root)!.querySelectorAll('.tool h3')]).toHaveLength(4);
      expect(root.querySelector('[data-testid=lobby]')).not.toBeNull();
      expect(layer(root).hidden).toBe(true);
    });

    it('shows the same page when the room gives up later, and lets go of the room', async () => {
      let giveUp: () => void = () => {};
      const room = fakeRoom();
      const root = await render({ connection, fetchFn: serve(200, me), mountRoom: (roomDeps) => {
        giveUp = roomDeps.onUnavailable;
        return room;
      }, pathname: '/' });
      expect(root.querySelector('.room')).toBe(room.element);
      expect(page(root)).toBeNull();

      giveUp();
      giveUp();

      expect(room.destroy).toHaveBeenCalledTimes(1);
      expect(root.querySelector('.room')).toBeNull();
      expect(root.querySelector('.casino')?.classList.contains('casino--room')).toBe(false);
      expect([...root.querySelectorAll('.room-notice')].map(e => e.textContent)).toEqual([line]);
      expect([...page(root)!.querySelectorAll('.game h2')]).toHaveLength(5);
      expect([...root.querySelector('.casino')!.children].map(child => child.className)).toEqual(['header', 'lobby', 'dialog-layer']);
    });

    it('shows it too when the room gives up before it is even handed over', async () => {
      const room = fakeRoom();

      const root = await render({ connection, fetchFn: serve(200, me), mountRoom: (roomDeps) => {
        roomDeps.onUnavailable();
        return room;
      }, pathname: '/' });

      expect(room.destroy).toHaveBeenCalledTimes(1);
      expect(root.querySelector('.room')).toBeNull();
      expect([...root.querySelectorAll('.room-notice')]).toHaveLength(1);
      expect(page(root)).not.toBeNull();
    });

    it('opens its games in the dialog, goes back to the list there, and closes to the page', async () => {
      const root = await render({ connection, fetchFn: serve(200, me), mountRoom: () => {
        throw new Error('no canvas');
      }, pathname: '/' });

      page(root)!.querySelector<HTMLButtonElement>('[data-game=slots] button')!.click();
      const dialog = root.querySelector<HTMLElement>('[role=dialog]')!;
      expect(layer(root).hidden).toBe(false);
      expect(dialog.querySelector('.game-screen h1')?.textContent).toBe('Slots');
      expect(page(root)?.hasAttribute('inert')).toBe(true);

      dialog.querySelector<HTMLButtonElement>('.game-bar button')!.click();
      expect(dialog.querySelector('.lobby')).not.toBeNull();
      expect(dialog.querySelector('.room-notice')).toBeNull();
      dialog.querySelector<HTMLButtonElement>('[data-game=blackjack] button')!.click();
      expect(dialog.querySelector('.game-screen h1')?.textContent).toBe('Blackjack');

      press('Escape');
      expect(layer(root).hidden).toBe(true);
      expect(page(root)?.hasAttribute('inert')).toBe(false);
      expect(page(root)?.querySelector('.game')).not.toBeNull();
      expect(document.activeElement).toBe(root.querySelector('[data-testid=lobby]'));
    });

    it('opens the list from Lobby as well, and a late failure leaves an open dialog alone', async () => {
      let giveUp: () => void = () => {};
      const root = await render({ connection, fetchFn: serve(200, me), mountRoom: (roomDeps) => {
        giveUp = roomDeps.onUnavailable;
        return fakeRoom();
      }, pathname: '/' });
      const dialog = openLobby(root);
      dialog.querySelector<HTMLButtonElement>('[data-game=slots] button')!.click();

      giveUp();

      expect(dialog.querySelector('.game-screen h1')?.textContent).toBe('Slots');
      expect(layer(root).hidden).toBe(false);
      expect(page(root)?.hasAttribute('inert')).toBe(true);

      press('Escape');
      expect(page(root)?.hasAttribute('inert')).toBe(false);
      expect(document.activeElement).toBe(root.querySelector('[data-testid=lobby]'));
    });

    it('plays offline as the list does: every game says coming soon', async () => {
      const root = await render({ fetchFn: serve(200, me), mountRoom: () => {
        throw new Error('no canvas');
      }, pathname: '/' });

      expect([...page(root)!.querySelectorAll('.game button')].map(b => b.textContent)).toEqual(['Coming soon', 'Coming soon', 'Coming soon', 'Coming soon', 'Coming soon']);
    });
  });

  it('sends the player to the login when the connection finds the login gone', async () => {
    let lost: () => void = () => {};
    const goToLogin = vi.fn();
    const connection = {
      on: () => () => {},
      onSessionLost: (listener: () => void) => {
        lost = listener;
        return () => {};
      },
      onStatus: () => () => {},
      start: async () => Promise.resolve(),
      status: 'idle',
    } as unknown as CasinoConnection;
    await render({ connection, fetchFn: serve(200, me), goToLogin, pathname: '/' });

    lost();

    expect(goToLogin).toHaveBeenCalledTimes(1);
  });
});
