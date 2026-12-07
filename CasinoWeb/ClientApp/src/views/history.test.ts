import { describe, expect, it, vi } from 'vitest';

import type { HistoryPage, HistoryRow } from '@/protocol';

import { CallRefusedError } from '@/casinoApi';
import { amountText, renderHistoryScreen } from '@/views/history';

function entry(id: number, overrides: Partial<HistoryRow> = {}): HistoryRow {
  return { amount: 10, createdAt: '2026-12-07T10:00:00Z', description: '', emoji: '📈', id, title: 'Won Blackjack', ...overrides };
}

function setup(pages: (HistoryPage | Error)[]) {
  const queue = [...pages];
  const history = vi.fn(async (_beforeId: number | null) => {
    const next = queue.shift()!;
    if (next instanceof Error)
      throw next;
    return Promise.resolve(next);
  });
  const onBack = vi.fn();
  const screen = renderHistoryScreen({ api: { history }, formatTime: iso => `at ${iso}`, onBack });
  document.body.append(screen.element);
  return { history, onBack, screen };
}

const rows = (screen: { element: HTMLElement }): string[] => [...screen.element.querySelectorAll('.history-row')].map(r => r.textContent ?? '');
const more = (screen: { element: HTMLElement }): HTMLButtonElement => screen.element.querySelector<HTMLButtonElement>('[data-testid=more]')!;
const message = (screen: { element: HTMLElement }): HTMLElement => screen.element.querySelector<HTMLElement>('[data-testid=message]')!;

describe('amountText', () => {
  it('words an amount as the Discord history does', () => {
    expect(amountText(100)).toBe('+100 tokens');
    expect(amountText(0)).toBe('+0 tokens');
    expect(amountText(-30)).toBe('-30 tokens');
    expect(amountText(-1500)).toBe('-1,500 tokens');
  });
});

describe('history screen', () => {
  it('asks for the newest page and shows each row with its title, amount, time and description', async () => {
    const { history, screen } = setup([{ hasMore: false, rows: [entry(9, { amount: -30, description: 'a note', emoji: '🎁', title: 'Gift to Bob' }), entry(8)] }]);

    await vi.waitFor(() => expect(rows(screen)).toHaveLength(2));

    expect(history).toHaveBeenCalledWith(null);
    expect(rows(screen)[0]).toBe('🎁 Gift to Bob-30 tokens · at 2026-12-07T10:00:00Za note');
    expect(rows(screen)[1]).toBe('📈 Won Blackjack+10 tokens · at 2026-12-07T10:00:00Z');
    expect(more(screen).hidden).toBe(true);
    expect(message(screen).textContent).toBe('');
  });

  it('adds the next page below the last row seen when Show more is pressed', async () => {
    const { history, screen } = setup([
      { hasMore: true, rows: [entry(30), entry(29)] },
      { hasMore: false, rows: [entry(28)] },
    ]);
    await vi.waitFor(() => expect(more(screen).hidden).toBe(false));

    more(screen).click();
    await vi.waitFor(() => expect(rows(screen)).toHaveLength(3));

    expect(history).toHaveBeenLastCalledWith(29);
    expect(more(screen).hidden).toBe(true);
  });

  it('says so when there is nothing yet', async () => {
    const { screen } = setup([{ hasMore: false, rows: [] }]);

    await vi.waitFor(() => expect(message(screen).textContent).toBe('No transactions yet.'));
  });

  it('shows a failure with a way to try again that asks for the same page', async () => {
    const { history, screen } = setup([new Error('offline'), { hasMore: false, rows: [entry(5)] }]);

    await vi.waitFor(() => expect(message(screen).dataset.error).toBe('true'));
    expect(more(screen).textContent).toBe('Try again');
    more(screen).click();
    await vi.waitFor(() => expect(rows(screen)).toHaveLength(1));

    expect(history).toHaveBeenNthCalledWith(2, null);
    expect(message(screen).dataset.error).toBeUndefined();
  });

  it('says why a refused call was refused', async () => {
    const { screen } = setup([new CallRefusedError('casino-closed')]);

    await vi.waitFor(() => expect(message(screen).textContent).toBe('The casino is closed right now.'));
  });

  it('goes back to the lobby', () => {
    const { onBack, screen } = setup([{ hasMore: false, rows: [entry(1)] }]);

    screen.element.querySelector<HTMLButtonElement>('.game-bar button')!.click();

    expect(onBack).toHaveBeenCalled();
  });

  it('never draws a server text as HTML', async () => {
    const { screen } = setup([{ hasMore: false, rows: [entry(1, { title: '<b>Gift</b>' })] }]);

    await vi.waitFor(() => expect(rows(screen)).toHaveLength(1));

    expect(screen.element.querySelector('.history-title b')).toBeNull();
  });
});
