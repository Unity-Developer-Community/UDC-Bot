import type { GameStatistic } from '@/protocol';

import { h } from '@/dom';
import { formatTokens } from '@/games/slots/slotsGame';
import { percentText, signedAmount, signedAverage } from '@/views/numbers';
import { refusalMessage } from '@/views/refusal';

export interface StatisticsApi {
  statistics: () => Promise<GameStatistic[]>;
}

export interface StatisticsScreenDeps {
  api: StatisticsApi;
  onBack: () => void;
}

export interface StatisticsScreen {
  element: HTMLElement;
  destroy: () => void;
}

/** The lines of one game, worded as `/casino statistics` words them. */
export function statisticLines(entry: GameStatistic): string[] {
  return [
    `Wins: ${formatTokens(entry.wins)} | Losses: ${formatTokens(entry.losses)} | Total: ${formatTokens(entry.totalGames)}`,
    `${entry.winPercentage >= 50 ? '📈' : '📉'} Win rate: ${percentText(entry.winPercentage)}`,
    `${entry.netProfit >= 0 ? '💰' : '💸'} Net profit: ${signedAmount(entry.netProfit)} tokens`,
    `Average profit per game: ${signedAverage(entry.averageProfit)} tokens`,
  ];
}

/** The member's results per game: wins, losses, win rate, net and average profit, the most played game first. */
export function renderStatisticsScreen(deps: StatisticsScreenDeps): StatisticsScreen {
  let destroyed = false;

  const backButton = h('button', { class: 'button secondary', type: 'button' }, '← Lobby');
  backButton.addEventListener('click', deps.onBack);

  const list = h('ul', { 'class': 'stat-cards', 'aria-label': 'Games', 'role': 'list' });
  const message = h('p', { 'class': 'message', 'data-testid': 'message', 'role': 'status' }, 'Loading…');
  const retryButton = h('button', { 'class': 'button', 'data-testid': 'retry', 'type': 'button' }, 'Try again');
  retryButton.hidden = true;

  function card(entry: GameStatistic): HTMLElement {
    return h(
      'li',
      { 'class': 'stat-card', 'data-game': entry.game },
      h('h2', {}, entry.game),
      h('ul', { class: 'stat-lines' }, ...statisticLines(entry).map(line => h('li', {}, line))),
    );
  }

  async function load(): Promise<void> {
    retryButton.disabled = true;
    message.textContent = 'Loading…';
    delete message.dataset.error;
    try {
      const entries = await deps.api.statistics();
      if (destroyed)
        return;
      list.replaceChildren(...entries.map(card));
      message.textContent = entries.length === 0
        ? 'No game statistics available yet. Play some games to generate statistics!'
        : `Total games tracked: ${formatTokens(entries.reduce((sum, entry) => sum + entry.totalGames, 0))}`;
      retryButton.hidden = true;
    }
    catch (error) {
      if (destroyed)
        return;
      message.textContent = refusalMessage(error, 'Could not load the statistics. Check your connection and try again.');
      message.dataset.error = 'true';
      retryButton.hidden = false;
    }
    finally {
      retryButton.disabled = false;
    }
  }
  retryButton.addEventListener('click', () => void load());

  const element = h(
    'main',
    { class: 'game-screen' },
    h('div', { class: 'game-bar' }, backButton, h('h1', {}, 'Statistics')),
    list,
    message,
    retryButton,
  );
  void load();

  return {
    element,
    destroy() {
      destroyed = true;
    },
  };
}
