import { afterEach, describe, expect, it, vi } from 'vitest';

import type { Me } from '@/api';
import type { CasinoConnection } from '@/connection';
import type { DailyClaim } from '@/protocol';

import { startApp } from '@/app';

const addTokens = vi.fn();
const destroy = vi.fn();

// The real table needs a canvas; only what the page does with the open screen matters here.
vi.mock('@/games/blackjack/blackjackPage', () => ({
  renderBlackjackScreen: () => ({ addTokens, destroy, element: document.createElement('div') }),
}));

const me: Me = { avatarUrl: 'https://cdn.example/a.png', balance: 500, casinoEnabled: true, daily: { secondsUntilNext: 0, tokens: 100 }, id: '1', name: 'Ada' };

afterEach(() => {
  document.body.replaceChildren();
});

async function openBlackjack(): Promise<{ claim: (claim: DailyClaim) => Promise<void>; root: HTMLElement }> {
  let answer: DailyClaim | undefined;
  const connection = {
    invoke: vi.fn(async () => Promise.resolve(answer)),
    on: () => () => {},
    onSessionLost: () => () => {},
    onStatus: () => () => {},
    start: async () => Promise.resolve(),
    status: 'idle',
  } as unknown as CasinoConnection;
  const root = document.createElement('div');
  document.body.append(root);
  await startApp(root, {
    connection,
    fetchFn: async () => Promise.resolve(new Response(JSON.stringify(me))),
    mountRoom: () => ({ destroy: () => {}, element: document.createElement('main') }),
    pathname: '/',
  });
  root.querySelector<HTMLButtonElement>('[data-testid=lobby]')!.click();
  root.querySelector<HTMLButtonElement>('[data-game=blackjack] button')!.click();

  return {
    async claim(next) {
      answer = next;
      root.querySelector<HTMLButtonElement>('[data-testid=daily]')!.click();
      await vi.waitFor(() => expect(root.querySelector('[data-testid=toast]')?.textContent).not.toBe(''));
    },
    root,
  };
}

describe('claiming the daily reward with a game open in the dialog', () => {
  it('tells the open screen to raise its limit by the awarded tokens', async () => {
    addTokens.mockClear();
    const { claim } = await openBlackjack();

    await claim({ awarded: 100, balance: 600, daily: { secondsUntilNext: 86_400, tokens: 100 }, status: 'ok' });

    expect(addTokens).toHaveBeenCalledExactlyOnceWith(100);
  });

  it('leaves the open screen alone when the reward was already claimed', async () => {
    addTokens.mockClear();
    const { claim } = await openBlackjack();

    await claim({ awarded: 0, balance: 500, daily: { secondsUntilNext: 3600, tokens: 100 }, status: 'notYet' });

    expect(addTokens).not.toHaveBeenCalled();
  });

  it('leaves a screen alone once the dialog closed it', async () => {
    addTokens.mockClear();
    destroy.mockClear();
    const { claim, root } = await openBlackjack();

    root.querySelector<HTMLButtonElement>('.dialog-close')!.click();
    await claim({ awarded: 100, balance: 600, daily: { secondsUntilNext: 86_400, tokens: 100 }, status: 'ok' });

    expect(destroy).toHaveBeenCalledTimes(1);
    expect(addTokens).not.toHaveBeenCalled();
    expect(root.querySelector('[data-testid=balance]')?.textContent).toBe('600 tokens');
  });
});
