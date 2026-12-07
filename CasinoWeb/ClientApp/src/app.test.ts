import { describe, expect, it, vi } from 'vitest';

import type { Me } from '@/api';
import type { CasinoConnection, ConnectionStatus } from '@/connection';

import { startApp } from '@/app';

const me: Me = { avatarUrl: 'https://cdn.example/a.png', balance: 12345, casinoEnabled: true, id: '1', name: 'Ada <b>' };

function serve(status: number, body?: unknown): typeof fetch {
  return async () => Promise.resolve(new Response(body === undefined ? null : JSON.stringify(body), { status }));
}

async function render(deps: Parameters<typeof startApp>[1]) {
  const root = document.createElement('div');
  await startApp(root, deps);
  return root;
}

describe('startApp', () => {
  it('offers the Discord login to someone not logged in', async () => {
    const root = await render({ fetchFn: serve(401), pathname: '/' });

    expect(root.querySelector('a')?.getAttribute('href')).toBe('/login?returnUrl=%2F');
  });

  it('shows the player and the lobby entries to a member', async () => {
    const root = await render({ fetchFn: serve(200, me), pathname: '/' });

    expect(root.querySelector('.player-name')?.textContent).toBe('Ada <b>');
    expect(root.querySelector('[data-testid=balance]')?.textContent).toBe('12,345 tokens');
    expect(root.querySelector('.player-name b')).toBeNull();
    expect(root.querySelector('img.avatar')?.getAttribute('src')).toBe(me.avatarUrl);
    expect([...root.querySelectorAll('.game h2')].map(e => e.textContent)).toEqual(['Slots', 'Blackjack', 'Blackjack tables', 'Poker', 'Rock Paper Scissors']);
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

  it('shows the closed page, with the header, when the casino is closed', async () => {
    const root = await render({ fetchFn: serve(200, { ...me, balance: null, casinoEnabled: false }), pathname: '/' });

    expect(root.querySelector('main h1')?.textContent).toBe('Casino closed');
    expect(root.querySelector('.game')).toBeNull();
    expect(root.querySelector('.header')).not.toBeNull();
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

    root.querySelector<HTMLButtonElement>('.header button')!.click();
    await vi.waitFor(() => expect(restart).toHaveBeenCalled());

    expect(fetchFn).toHaveBeenCalledWith('/api/logout', { method: 'POST' });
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

    expect([...root.querySelectorAll('.game button')].map(b => b.textContent)).toEqual(['Coming soon', 'Coming soon', 'Coming soon', 'Coming soon', 'Coming soon']);
  });

  it('opens each game from the lobby and returns to it', async () => {
    const connection = {
      invoke: vi.fn(async () => new Promise(() => {})),
      on: () => () => {},
      onSessionLost: () => () => {},
      onStatus: () => () => {},
      start: async () => Promise.resolve(),
      status: 'idle',
    } as unknown as CasinoConnection;
    const root = await render({ connection, fetchFn: serve(200, me), pathname: '/' });

    root.querySelector<HTMLButtonElement>('[data-game=slots] button')!.click();
    expect(root.querySelector('.game-screen h1')?.textContent).toBe('Slots');
    expect(root.querySelector('.header')).not.toBeNull();

    root.querySelector<HTMLButtonElement>('.game-bar button')!.click();
    expect(root.querySelector('.lobby')).not.toBeNull();

    root.querySelector<HTMLButtonElement>('[data-game=blackjack] button')!.click();
    expect(root.querySelector('.game-screen h1')?.textContent).toBe('Blackjack');
    root.querySelector<HTMLButtonElement>('.game-bar button')!.click();
    expect(root.querySelector('.lobby')).not.toBeNull();
  });

  describe('blackjack tables', () => {
    const stakes = { bigBlind: 10, maxCommit: 20, minBalance: 10, smallBlind: 0 };
    const state = (table: unknown) => ({ balance: 500, blackjack: { hand: null, minBet: 1 }, casinoEnabled: true, slots: {}, tables: { allowAiSeats: false, kinds: [{ kind: 'blackjack', stakes: [stakes] }], table } });
    const seated = { blackjackHand: null, hand: null, handRunning: false, id: 4, kind: 'blackjack', maxSeats: 6, mySeat: 0, nextHandSecondsLeft: null, rpsHand: null, seats: [{ away: false, isAi: false, name: 'Ada', seat: 0 }], stakes, turnSeat: null, turnSecondsLeft: null };

    function tablesConnection(table: unknown) {
      return {
        invoke: vi.fn(async (method: string) => Promise.resolve(method === 'GetState' ? state(table) : [])),
        on: () => () => {},
        onReconnected: () => () => {},
        onSessionLost: () => () => {},
        onStatus: () => () => {},
        start: async () => Promise.resolve(),
        status: 'connected',
      } as unknown as CasinoConnection;
    }

    it('opens Blackjack tables from the lobby and returns to it', async () => {
      const root = await render({ connection: tablesConnection(null), fetchFn: serve(200, me), pathname: '/' });

      root.querySelector<HTMLButtonElement>('[data-game=blackjack-tables] button')!.click();
      expect(root.querySelector('.game-screen h1')?.textContent).toBe('Blackjack tables');
      await vi.waitFor(() => expect(root.querySelector('.tables-view')).not.toBeNull());
      root.querySelector<HTMLButtonElement>('.game-bar button')!.click();

      expect(root.querySelector('.lobby')).not.toBeNull();
    });

    it('goes back to the blackjack table the member still sits at after a reload', async () => {
      const root = await render({ connection: tablesConnection(seated), fetchFn: serve(200, me), pathname: '/' });

      await vi.waitFor(() => expect(root.querySelector('.game-screen h1')?.textContent).toBe('Blackjack tables'));
      await vi.waitFor(() => expect(root.querySelector('[data-testid=info]')?.textContent).toBe('Table 4 · Bet 10'));
    });

    it('opens Rock Paper Scissors from the lobby and returns to it', async () => {
      const root = await render({ connection: tablesConnection(null), fetchFn: serve(200, me), pathname: '/' });

      root.querySelector<HTMLButtonElement>('[data-game=rock-paper-scissors] button')!.click();
      expect(root.querySelector('.game-screen h1')?.textContent).toBe('Rock Paper Scissors');
      await vi.waitFor(() => expect(root.querySelector('.tables-view')).not.toBeNull());
      root.querySelector<HTMLButtonElement>('.game-bar button')!.click();

      expect(root.querySelector('.lobby')).not.toBeNull();
    });

    it('goes back to the Rock Paper Scissors table the member still sits at after a reload', async () => {
      const table = { ...seated, kind: 'rockPaperScissors', maxSeats: 2 };
      const root = await render({ connection: tablesConnection(table), fetchFn: serve(200, me), pathname: '/' });

      await vi.waitFor(() => expect(root.querySelector('.game-screen h1')?.textContent).toBe('Rock Paper Scissors'));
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

      const connected = await render({ connection, fetchFn: serve(200, me), pathname: '/' });
      const offline = await render({ fetchFn: serve(200, me), pathname: '/' });

      expect([...connected.querySelectorAll('.tool h3')].map(e => e.textContent)).toEqual(['History', 'Statistics', 'Leaderboards', 'Gift']);
      expect(offline.querySelector('.tool')).toBeNull();
    });

    it('opens History and Gift from the lobby and returns to it', async () => {
      const { connection } = toolConnection(async () => Promise.resolve({ hasMore: false, rows: [] }));
      const root = await render({ connection, fetchFn: serve(200, me), pathname: '/' });

      root.querySelector<HTMLButtonElement>('[data-tool=history] button')!.click();
      expect(root.querySelector('.game-screen h1')?.textContent).toBe('History');
      root.querySelector<HTMLButtonElement>('.game-bar button')!.click();
      expect(root.querySelector('.lobby')).not.toBeNull();

      root.querySelector<HTMLButtonElement>('[data-tool=gift] button')!.click();
      expect(root.querySelector('.game-screen h1')?.textContent).toBe('Gift tokens');
      root.querySelector<HTMLButtonElement>('.game-bar button')!.click();
      expect(root.querySelector('.lobby')).not.toBeNull();
    });

    it('opens Statistics and Leaderboards from the lobby and returns to it', async () => {
      const { connection, invoke } = toolConnection(async (method) => {
        if (method === 'Statistics')
          return Promise.resolve([]);
        return Promise.resolve({ top: [], totalPlayers: 0, you: null });
      });
      const root = await render({ connection, fetchFn: serve(200, me), pathname: '/' });

      root.querySelector<HTMLButtonElement>('[data-tool=statistics] button')!.click();
      expect(root.querySelector('.game-screen h1')?.textContent).toBe('Statistics');
      root.querySelector<HTMLButtonElement>('.game-bar button')!.click();
      expect(root.querySelector('.lobby')).not.toBeNull();

      root.querySelector<HTMLButtonElement>('[data-tool=leaderboards] button')!.click();
      expect(root.querySelector('.game-screen h1')?.textContent).toBe('Leaderboards');
      expect(invoke).toHaveBeenCalledWith('TokenLeaderboard');
      expect(invoke).toHaveBeenCalledWith('GameLeaderboard', null);
      root.querySelector<HTMLButtonElement>('.game-bar button')!.click();
      expect(root.querySelector('.lobby')).not.toBeNull();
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
      root.querySelector<HTMLButtonElement>('[data-tool=gift] button')!.click();
      const recipient = root.querySelector<HTMLInputElement>('[data-testid=recipient]')!;
      recipient.value = 'bob';
      recipient.dispatchEvent(new Event('input'));
      await vi.waitFor(() => expect(root.querySelector('.members button')).not.toBeNull());
      root.querySelector<HTMLButtonElement>('.members button')!.click();
      const amount = root.querySelector<HTMLInputElement>('[data-testid=amount]')!;
      amount.value = '1345';
      amount.dispatchEvent(new Event('input'));

      root.querySelector<HTMLFormElement>('.gift-form')!.requestSubmit();

      await vi.waitFor(() => expect(root.querySelector('.lobby')).not.toBeNull());
      expect(root.querySelector('[data-testid=balance]')?.textContent).toBe('11,000 tokens');
      expect(root.querySelector('[data-testid=toast]')?.textContent).toBe('You gifted 1,345 tokens to Bob.');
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
