import { h } from '@/dom';

export interface Game {
  id: string;
  description: string;
  title: string;
}

export const GAMES: readonly Game[] = [
  { id: 'slots', title: 'Slots', description: 'Spin the reels, hold a symbol, win the jackpot.' },
  { id: 'blackjack', title: 'Blackjack', description: 'Beat the dealer to 21.' },
  { id: 'blackjack-tables', title: 'Blackjack tables', description: 'Play blackjack against the dealer with other members at a shared table.' },
  { id: 'poker', title: 'Poker', description: 'Texas Hold\'em against other members at shared tables.' },
  { id: 'rock-paper-scissors', title: 'Rock Paper Scissors', description: 'Beat another member at a shared table, winner takes both bets.' },
];

export interface TokenTool {
  id: string;
  description: string;
  title: string;
}

/** The things a member does with their tokens outside a game; each opens a screen. */
export const TOKEN_TOOLS: readonly TokenTool[] = [
  { id: 'history', title: 'History', description: 'Every token you won, lost, gifted or received.' },
  { id: 'statistics', title: 'Statistics', description: 'Your wins, losses and profit in each game.' },
  { id: 'leaderboards', title: 'Leaderboards', description: 'The richest members and the best players.' },
  { id: 'gift', title: 'Gift', description: 'Send tokens to another member.' },
];

/**
 * The game entries. The games in `playable` open through `onOpen`; the others say in text that they are not available yet.
 * The `Tokens` list follows only when `onOpenTool` is given, as the tools need the connection.
 */
export function renderLobby(playable: ReadonlySet<string>, onOpen: (gameId: string) => void, onOpenTool?: (toolId: string) => void): HTMLElement {
  return h(
    'main',
    { class: 'lobby' },
    h('h1', {}, 'Lobby'),
    h(
      'ul',
      { class: 'games' },
      ...GAMES.map((game) => {
        const open = playable.has(game.id);
        const button = h('button', { class: 'button', type: 'button', ...(open ? {} : { disabled: '' }) }, open ? 'Play' : 'Coming soon');
        if (open)
          button.addEventListener('click', () => onOpen(game.id));
        return h(
          'li',
          { 'class': 'game', 'data-game': game.id },
          h('h2', {}, game.title),
          h('p', {}, game.description),
          button,
        );
      }),
    ),
    ...(onOpenTool ? [renderTokenTools(onOpenTool)] : []),
  );
}

function renderTokenTools(onOpenTool: (toolId: string) => void): HTMLElement {
  return h(
    'section',
    { class: 'tokens-section' },
    h('h2', {}, 'Tokens'),
    h(
      'ul',
      { class: 'games tools' },
      ...TOKEN_TOOLS.map((tool) => {
        const button = h('button', { class: 'button', type: 'button' }, 'Open');
        button.addEventListener('click', () => onOpenTool(tool.id));
        return h(
          'li',
          { 'class': 'tool', 'data-tool': tool.id },
          h('h3', {}, tool.title),
          h('p', {}, tool.description),
          button,
        );
      }),
    ),
  );
}
