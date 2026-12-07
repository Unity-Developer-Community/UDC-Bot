import type { GameLeaderboard, GameStanding, TokenLeaderboard, TokenStanding } from '@/protocol';

import { h } from '@/dom';
import { formatTokens } from '@/games/slots/slotsGame';
import { percentText, signedAmount } from '@/views/numbers';
import { refusalMessage } from '@/views/refusal';

export interface LeaderboardsApi {
  gameLeaderboard: (game: string | null) => Promise<GameLeaderboard>;
  tokenLeaderboard: () => Promise<TokenLeaderboard>;
}

export interface LeaderboardsScreenDeps {
  api: LeaderboardsApi;
  onBack: () => void;
}

export interface LeaderboardsScreen {
  element: HTMLElement;
  destroy: () => void;
}

/** The game filters: the names are the ones the server accepts; `null` is every game. */
export const LEADERBOARD_GAMES: readonly { label: string; value: string | null }[] = [
  { label: 'All games', value: null },
  { label: 'Slots', value: 'Slots' },
  { label: 'Blackjack', value: 'Blackjack' },
  { label: 'Texas Hold\'em', value: 'Texas Hold\'em' },
  { label: 'Rock Paper Scissors', value: 'Rock Paper Scissors' },
  { label: 'Poker (five-card draw)', value: 'Poker' },
];

/** `🥇`, `🥈`, `🥉`, then `4.`: the rank as the Discord leaderboards show it. */
export function rankText(rank: number): string {
  return ['🥇', '🥈', '🥉'][rank - 1] ?? `${rank}.`;
}

export function tokenStandingText(standing: TokenStanding): string {
  return `${rankText(standing.rank)} ${standing.name}${standing.isYou ? ' (you)' : ''}: ${formatTokens(standing.tokens)} tokens`;
}

export function gameStandingLines(standing: GameStanding): string[] {
  return [
    `Score: ${standing.score.toFixed(2)}`,
    `Games: ${formatTokens(standing.totalGames)} | W/L: ${standing.wins}/${standing.losses}`,
    `Win rate: ${percentText(standing.winPercentage)}`,
    `${standing.netProfit >= 0 ? '💰' : '💸'} Profit: ${signedAmount(standing.netProfit)}`,
  ];
}

/**
 * The two rankings of the Discord casino: the 15 richest members, and the 9 best scores for one game or all of them.
 * Each shows the member's own row after the top when they are outside it.
 */
export function renderLeaderboardsScreen(deps: LeaderboardsScreenDeps): LeaderboardsScreen {
  let destroyed = false;
  // A slow answer for an earlier filter must not replace the ranking of a later one.
  let gameSerial = 0;
  let game: string | null = null;

  const backButton = h('button', { class: 'button secondary', type: 'button' }, '← Lobby');
  backButton.addEventListener('click', deps.onBack);

  function part(testId: string): { footer: HTMLElement; list: HTMLElement; message: HTMLElement; retry: HTMLButtonElement } {
    return {
      footer: h('p', { 'class': 'standings-footer', 'data-testid': `${testId}-footer` }),
      list: h('ul', { 'class': 'standings', 'data-testid': `${testId}-list`, 'role': 'list' }),
      message: h('p', { 'class': 'message', 'data-testid': `${testId}-message`, 'role': 'status' }, 'Loading…'),
      retry: h('button', { 'class': 'button', 'data-testid': `${testId}-retry`, 'type': 'button' }, 'Try again'),
    };
  }

  const tokens = part('tokens');
  const games = part('games');
  tokens.retry.hidden = true;
  games.retry.hidden = true;

  function fail(target: ReturnType<typeof part>, error: unknown, what: string): void {
    target.list.replaceChildren();
    target.footer.textContent = '';
    target.message.textContent = refusalMessage(error, `Could not load ${what}. Check your connection and try again.`);
    target.message.dataset.error = 'true';
    target.retry.hidden = false;
  }

  function standingItem(lines: string[], isYou: boolean, extra = false): HTMLElement {
    const [first, ...rest] = lines;
    return h(
      'li',
      { 'class': extra ? 'standing own-row' : 'standing', 'data-you': String(isYou) },
      h('span', { class: 'standing-title' }, first ?? ''),
      ...rest.map(line => h('span', { class: 'standing-detail' }, line)),
    );
  }

  async function loadTokens(): Promise<void> {
    tokens.retry.hidden = true;
    tokens.message.textContent = 'Loading…';
    delete tokens.message.dataset.error;
    try {
      const board = await deps.api.tokenLeaderboard();
      if (destroyed)
        return;
      tokens.list.replaceChildren(
        ...board.top.map(standing => standingItem([tokenStandingText(standing)], standing.isYou)),
        ...(board.you ? [standingItem([tokenStandingText(board.you)], true, true)] : []),
      );
      tokens.message.textContent = board.top.length === 0 ? 'No users found in the casino system yet.' : '';
      tokens.footer.textContent = board.top.length === 0 ? '' : `Showing top ${board.top.length} out of ${board.totalPlayers} players`;
    }
    catch (error) {
      if (!destroyed)
        fail(tokens, error, 'the token leaderboard');
    }
  }

  async function loadGames(): Promise<void> {
    const serial = ++gameSerial;
    const filter = game;
    const label = LEADERBOARD_GAMES.find(entry => entry.value === filter)?.label ?? 'this game';
    games.retry.hidden = true;
    games.message.textContent = 'Loading…';
    delete games.message.dataset.error;
    try {
      const board = await deps.api.gameLeaderboard(filter);
      if (destroyed || serial !== gameSerial)
        return;
      games.list.replaceChildren(
        ...board.top.map(standing => standingItem([`${rankText(standing.rank)} ${standing.name}${standing.isYou ? ' (you)' : ''}`, ...gameStandingLines(standing)], standing.isYou)),
        ...(board.you ? [standingItem([`${rankText(board.you.rank)} ${board.you.name} (you)`, ...gameStandingLines(board.you)], true, true)] : []),
      );
      if (board.top.length === 0) {
        games.message.textContent = filter === null
          ? 'No game data found yet. Play some casino games to generate leaderboards!'
          : `No players found for ${label} yet.`;
        games.footer.textContent = '';
      }
      else {
        games.message.textContent = '';
        games.footer.textContent = filter === null
          ? `Showing top ${board.top.length} out of ${board.totalPlayers} players across all games`
          : `Showing top ${board.top.length} out of ${board.totalPlayers} ${label} players`;
      }
    }
    catch (error) {
      if (!destroyed && serial === gameSerial)
        fail(games, error, 'the game leaderboard');
    }
  }

  const select = h(
    'select',
    { 'class': 'bet-input stakes-select', 'data-testid': 'game-filter', 'id': 'leaderboard-game', 'name': 'game' },
    ...LEADERBOARD_GAMES.map(entry => h('option', { value: entry.value ?? '' }, entry.label)),
  );
  select.addEventListener('change', () => {
    game = select.value === '' ? null : select.value;
    void loadGames();
  });
  tokens.retry.addEventListener('click', () => void loadTokens());
  games.retry.addEventListener('click', () => void loadGames());

  const element = h(
    'main',
    { class: 'game-screen' },
    h('div', { class: 'game-bar' }, backButton, h('h1', {}, 'Leaderboards')),
    h(
      'section',
      { 'class': 'board', 'data-board': 'tokens' },
      h('h2', {}, '🏆 Casino Token Leaderboard'),
      tokens.list,
      tokens.message,
      tokens.footer,
      tokens.retry,
    ),
    h(
      'section',
      { 'class': 'board', 'data-board': 'games' },
      h('h2', {}, '🏆 Game Leaderboard'),
      h('div', { class: 'bet' }, h('label', { for: 'leaderboard-game' }, 'Game'), select),
      h('p', { class: 'standings-footer' }, 'Ranked by score (Win rate × log₁₀(Total games + 1))'),
      games.list,
      games.message,
      games.footer,
      games.retry,
    ),
  );
  void loadTokens();
  void loadGames();

  return {
    element,
    destroy() {
      destroyed = true;
    },
  };
}
