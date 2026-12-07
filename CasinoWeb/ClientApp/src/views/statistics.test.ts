import { describe, expect, it, vi } from 'vitest';

import type { GameStatistic } from '@/protocol';

import { CallRefusedError } from '@/casinoApi';
import { renderStatisticsScreen, statisticLines } from '@/views/statistics';

function game(name: string, overrides: Partial<GameStatistic> = {}): GameStatistic {
  return { averageProfit: 5, game: name, losses: 3, netProfit: 20, totalGames: 4, winPercentage: 25, wins: 1, ...overrides };
}

function setup(answers: (GameStatistic[] | Error)[]) {
  const queue = [...answers];
  const statistics = vi.fn(async () => {
    const next = queue.shift()!;
    if (next instanceof Error)
      throw next;
    return Promise.resolve(next);
  });
  const onBack = vi.fn();
  const screen = renderStatisticsScreen({ api: { statistics }, onBack });
  document.body.append(screen.element);
  const q = <T extends HTMLElement>(selector: string): T => screen.element.querySelector<T>(selector)!;
  return { message: q('[data-testid=message]'), onBack, retry: q<HTMLButtonElement>('[data-testid=retry]'), screen, statistics };
}

describe('statisticLines', () => {
  it('words a game as /casino statistics does', () => {
    expect(statisticLines(game('Slots'))).toEqual([
      'Wins: 1 | Losses: 3 | Total: 4',
      '📉 Win rate: 25.0%',
      '💰 Net profit: +20 tokens',
      'Average profit per game: +5.0 tokens',
    ]);
  });

  it('marks a winning rate and a losing balance', () => {
    expect(statisticLines(game('Blackjack', { averageProfit: -2.5, netProfit: -5, winPercentage: 50 })).slice(1)).toEqual([
      '📈 Win rate: 50.0%',
      '💸 Net profit: -5 tokens',
      'Average profit per game: -2.5 tokens',
    ]);
  });
});

describe('statistics screen', () => {
  it('shows each game with its numbers, in the order the server sends, and the games tracked', async () => {
    const { message, screen } = setup([[game('Slots'), game('Texas Hold\'em', { averageProfit: 40, losses: 1, netProfit: 80, totalGames: 2, winPercentage: 50, wins: 1 })]]);

    await vi.waitFor(() => expect(screen.element.querySelectorAll('.stat-card')).toHaveLength(2));

    expect([...screen.element.querySelectorAll('.stat-card h2')].map(e => e.textContent)).toEqual(['Slots', 'Texas Hold\'em']);
    const holdem = screen.element.querySelector('[data-game="Texas Hold\'em"]')!;
    expect(holdem.textContent).toContain('Wins: 1 | Losses: 1 | Total: 2');
    expect(holdem.textContent).toContain('Net profit: +80 tokens');
    expect(holdem.textContent).toContain('Average profit per game: +40.0 tokens');
    expect(message.textContent).toBe('Total games tracked: 6');
  });

  it('says so when the member has not played', async () => {
    const { message } = setup([[]]);

    await vi.waitFor(() => expect(message.textContent).toBe('No game statistics available yet. Play some games to generate statistics!'));
  });

  it('shows a failure with a way to try again', async () => {
    const { message, retry, screen, statistics } = setup([new Error('offline'), [game('Slots')]]);

    await vi.waitFor(() => expect(message.dataset.error).toBe('true'));
    expect(retry.hidden).toBe(false);
    retry.click();
    await vi.waitFor(() => expect(screen.element.querySelectorAll('.stat-card')).toHaveLength(1));

    expect(statistics).toHaveBeenCalledTimes(2);
    expect(retry.hidden).toBe(true);
    expect(message.dataset.error).toBeUndefined();
  });

  it('words a refused call', async () => {
    const { message } = setup([new CallRefusedError('casino-closed')]);

    await vi.waitFor(() => expect(message.textContent).toBe('The casino is closed right now.'));
  });

  it('goes back to the lobby', () => {
    const { onBack, screen } = setup([[]]);

    screen.element.querySelector<HTMLButtonElement>('.game-bar button')!.click();

    expect(onBack).toHaveBeenCalledTimes(1);
  });
});
