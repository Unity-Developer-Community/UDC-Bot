import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import type { Me } from '@/api';
import type { DailyClaim } from '@/protocol';

import { CallRefusedError } from '@/casinoApi';
import { formatCountdown, renderHeader } from '@/views/header';

const me: Me = { avatarUrl: 'a', balance: 1000, casinoEnabled: true, daily: { secondsUntilNext: 0, tokens: 100 }, id: '1', name: 'Ada' };

function claim(overrides: Partial<DailyClaim> = {}): DailyClaim {
  return { awarded: 100, balance: 1100, daily: { secondsUntilNext: 86_400, tokens: 100 }, status: 'ok', ...overrides };
}

function button(root: HTMLElement): HTMLButtonElement {
  return root.querySelector<HTMLButtonElement>('[data-testid=daily]')!;
}

function toast(root: HTMLElement): HTMLElement {
  return root.querySelector<HTMLElement>('[data-testid=toast]')!;
}

function balanceText(root: HTMLElement): string | null | undefined {
  return root.querySelector('[data-testid=balance]')?.textContent;
}

async function click(root: HTMLElement): Promise<void> {
  button(root).click();
  await vi.advanceTimersByTimeAsync(0);
}

describe('formatCountdown', () => {
  it('shows hours and minutes, then minutes, then seconds', () => {
    expect(formatCountdown(5 * 3600 + 12 * 60)).toBe('5h 12m');
    expect(formatCountdown(12 * 60)).toBe('12m');
    expect(formatCountdown(60)).toBe('1m');
    expect(formatCountdown(59)).toBe('59s');
    expect(formatCountdown(45)).toBe('45s');
  });

  it('rounds minutes up so the text never reads 0m before the claim', () => {
    expect(formatCountdown(61)).toBe('2m');
    expect(formatCountdown(3601)).toBe('1h 1m');
  });
});

describe('renderHeader daily reward', () => {
  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  it('shows an enabled claim button with the amount when the reward is available', () => {
    const { element } = renderHeader(me, vi.fn(), { onClaim: vi.fn() });

    expect(button(element).textContent).toBe('Claim 100 tokens');
    expect(button(element).disabled).toBe(false);
  });

  it('shows a disabled countdown that becomes the claim button at 0 without a reload', () => {
    const waiting = { ...me, daily: { secondsUntilNext: 62, tokens: 100 } };
    const { element } = renderHeader(waiting, vi.fn(), { onClaim: vi.fn() });
    expect(button(element).textContent).toBe('Next daily in 2m');
    expect(button(element).disabled).toBe(true);

    vi.advanceTimersByTime(3000);
    expect(button(element).textContent).toBe('Next daily in 59s');

    vi.advanceTimersByTime(59_000);
    expect(button(element).textContent).toBe('Claim 100 tokens');
    expect(button(element).disabled).toBe(false);
  });

  it('has no daily button without a claim callback or without daily information', () => {
    expect(renderHeader(me, vi.fn()).element.querySelector('[data-testid=daily]')).toBeNull();
    expect(renderHeader({ ...me, daily: null }, vi.fn(), { onClaim: vi.fn() }).element.querySelector('[data-testid=daily]')).toBeNull();
    expect(renderHeader({ ...me, daily: undefined }, vi.fn(), { onClaim: vi.fn() }).element.querySelector('[data-testid=daily]')).toBeNull();
  });

  it('adds the awarded tokens, switches to the countdown and toasts for about 4 seconds', async () => {
    const onClaim = vi.fn(async () => Promise.resolve(claim({ balance: 99_999 })));
    const { element } = renderHeader(me, vi.fn(), { onClaim });

    await click(element);

    expect(balanceText(element)).toBe('1,100 tokens');
    expect(button(element).textContent).toBe('Next daily in 24h 0m');
    expect(button(element).disabled).toBe(true);
    expect(toast(element).hidden).toBe(false);
    expect(toast(element).textContent).toBe('Daily reward: +100 tokens');

    vi.advanceTimersByTime(4100);
    expect(toast(element).hidden).toBe(true);
  });

  it('switches to the countdown on notYet, with the balance unchanged', async () => {
    const onClaim = vi.fn(async () => Promise.resolve(claim({ awarded: 0, daily: { secondsUntilNext: 5 * 3600 + 12 * 60, tokens: 100 }, status: 'notYet' })));
    const { element } = renderHeader(me, vi.fn(), { onClaim });

    await click(element);

    expect(balanceText(element)).toBe('1,000 tokens');
    expect(button(element).textContent).toBe('Next daily in 5h 12m');
    expect(toast(element).textContent).toBe('Already claimed. Next daily in 5h 12m');
  });

  it('keeps the countdown for a second when notYet arrives with nothing left', async () => {
    const onClaim = vi.fn(async () => Promise.resolve(claim({ awarded: 0, daily: { secondsUntilNext: 0, tokens: 100 }, status: 'notYet' })));
    const { element } = renderHeader(me, vi.fn(), { onClaim });

    await click(element);

    expect(button(element).textContent).toBe('Next daily in 1s');
    expect(toast(element).textContent).toBe('Already claimed. Next daily in 1s');
  });

  it.each([
    [new CallRefusedError('slow-down'), 'Slow down: try again in a moment.'],
    [new CallRefusedError('casino-closed'), 'The casino is closed right now.'],
    [new Error('connection lost'), 'Could not claim the daily reward. Check your connection and try again.'],
  ])('keeps the button enabled and toasts a reason when the claim fails (%#)', async (error, text) => {
    const onClaim = vi.fn(async () => Promise.reject(error));
    const { element } = renderHeader(me, vi.fn(), { onClaim });

    await click(element);

    expect(button(element).disabled).toBe(false);
    expect(button(element).textContent).toBe('Claim 100 tokens');
    expect(balanceText(element)).toBe('1,000 tokens');
    expect(toast(element).textContent).toBe(text);
  });

  it('disables the button while a claim is running', async () => {
    let finish: (value: DailyClaim) => void = () => {};
    const onClaim = vi.fn(async () => new Promise<DailyClaim>((resolve) => {
      finish = resolve;
    }));
    const { element } = renderHeader(me, vi.fn(), { onClaim });

    await click(element);
    expect(button(element).disabled).toBe(true);
    button(element).click();
    expect(onClaim).toHaveBeenCalledTimes(1);

    finish(claim());
    await vi.advanceTimersByTimeAsync(0);
    expect(button(element).textContent).toBe('Next daily in 24h 0m');
  });
});

describe('renderHeader lobby button', () => {
  it('has a Lobby button that calls onLobby, and hands the button to the caller', () => {
    const onLobby = vi.fn();
    const header = renderHeader(me, vi.fn(), { onClaim: vi.fn(), onLobby });

    const lobby = header.element.querySelector<HTMLButtonElement>('[data-testid=lobby]');
    lobby?.click();

    expect(lobby?.textContent).toBe('Lobby');
    expect(lobby?.type).toBe('button');
    expect(header.lobbyButton).toBe(lobby);
    expect(onLobby).toHaveBeenCalledExactlyOnceWith();
  });

  it('has no Lobby button without onLobby, as on the closed page', () => {
    const header = renderHeader(me, vi.fn(), { onClaim: vi.fn() });

    expect(header.element.querySelector('[data-testid=lobby]')).toBeNull();
    expect(header.lobbyButton).toBeUndefined();
  });

  it('puts the Lobby button before the daily button and Log out', () => {
    const { element } = renderHeader(me, vi.fn(), { onClaim: vi.fn(), onLobby: vi.fn() });

    const order = [...element.querySelectorAll('.header-actions > *')].map(child => child.getAttribute('data-testid') ?? child.textContent);

    expect(order).toEqual(['lobby', 'daily', 'Log out']);
  });
});

describe('renderHeader layout', () => {
  it('puts the player and the status on the left, the buttons on the right and nothing between them', () => {
    const { element } = renderHeader(me, vi.fn(), { onClaim: vi.fn(), onLobby: vi.fn() });

    expect([...element.children].map(child => child.className)).toEqual(['player', 'status', 'header-actions', 'toast']);
  });

  it('has no brand: the room\'s sign says it', () => {
    const { element } = renderHeader(me, vi.fn(), { onClaim: vi.fn(), onLobby: vi.fn() });

    expect(element.querySelector('.brand')).toBeNull();
    expect(element.textContent).not.toContain('UDC Casino');
  });

  it('holds the Discord picture, the name and the balance in the player chip', () => {
    const { element } = renderHeader({ ...me, avatarUrl: 'https://cdn.example/a.png' }, vi.fn());

    const chip = element.querySelector<HTMLElement>('.player')!;

    expect(chip.querySelector<HTMLImageElement>('img.avatar')?.src).toBe('https://cdn.example/a.png');
    expect(chip.querySelector('.player-name')?.textContent).toBe('Ada');
    expect(chip.querySelector('[data-testid=balance]')?.textContent).toBe('1,000 tokens');
  });

  it('keeps the unit in an element of its own and shows a dash, with no unit, when the balance is not known', () => {
    const known = renderHeader(me, vi.fn());
    const unknown = renderHeader({ ...me, balance: null }, vi.fn());

    expect(known.element.querySelector('.balance .balance-unit')?.textContent).toBe('tokens');
    expect(balanceText(unknown.element)).toBe('—');

    unknown.setBalance(5);
    expect(balanceText(unknown.element)).toBe('5 tokens');
  });

  it('names the logout button by its text, which an icon accompanies', () => {
    const onLogout = vi.fn();
    const { element } = renderHeader(me, onLogout);

    const logout = element.querySelector<HTMLButtonElement>('.logout')!;
    logout.click();

    expect(logout.textContent).toBe('Log out');
    expect(logout.querySelector('svg')?.getAttribute('aria-hidden')).toBe('true');
    expect(onLogout).toHaveBeenCalledOnce();
  });
});

describe('renderHeader connection status', () => {
  const states = ['connected', 'connecting', 'offline', 'reconnecting'] as const;

  it.each([
    ['connected', 'Connected'],
    ['connecting', 'Connecting…'],
    ['offline', 'Offline'],
    ['reconnecting', 'Reconnecting…'],
  ] as const)('shows an icon and the word for %s', (state, word) => {
    const header = renderHeader(me, vi.fn());
    const status = header.element.querySelector<HTMLElement>('.status')!;
    expect(status.hidden).toBe(true);

    header.setStatus(state);

    expect(status.hidden).toBe(false);
    expect(status.dataset.status).toBe(state);
    expect(status.textContent).toBe(word);
    expect(status.querySelector('svg path')).not.toBeNull();
  });

  it('draws a different icon for each state, so the state never rests on color alone', () => {
    const header = renderHeader(me, vi.fn());
    const status = header.element.querySelector<HTMLElement>('.status')!;

    const icons = states.map((state) => {
      header.setStatus(state);
      return status.querySelector('svg')?.outerHTML;
    });

    expect(new Set(icons).size).toBe(states.length);
  });

  it('hides the status again when there is none to show', () => {
    const header = renderHeader(me, vi.fn());
    const status = header.element.querySelector<HTMLElement>('.status')!;
    header.setStatus('reconnecting');

    header.setStatus('idle');

    expect(status.hidden).toBe(true);
  });
});

describe('renderHeader notices and added tokens', () => {
  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  it('adds tokens to the shown balance instead of replacing it', () => {
    const header = renderHeader(me, vi.fn());

    header.addTokens(250);

    expect(balanceText(header.element)).toBe('1,250 tokens');
  });

  it('shows a notice for a few seconds', () => {
    const header = renderHeader(me, vi.fn());

    header.showToast('Grace gifted you 5 tokens');
    expect(toast(header.element).hidden).toBe(false);
    expect(toast(header.element).textContent).toBe('Grace gifted you 5 tokens');
    vi.advanceTimersByTime(4000);

    expect(toast(header.element).hidden).toBe(true);
  });
});
