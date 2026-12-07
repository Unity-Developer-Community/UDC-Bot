import { describe, expect, it, vi } from 'vitest';

import type { GameLeaderboard, GameStanding, TokenLeaderboard, TokenStanding } from '@/protocol';

import { CallRefusedError } from '@/casinoApi';
import { gameStandingLines, LEADERBOARD_GAMES, rankText, renderLeaderboardsScreen, tokenStandingText } from '@/views/leaderboards';

const token = (rank: number, name: string, tokens: number, isYou = false): TokenStanding => ({ isYou, name, rank, tokens });

function standing(rank: number, name: string, overrides: Partial<GameStanding> = {}): GameStanding {
  return { isYou: false, losses: 1, name, netProfit: 110, rank, score: 52.4, totalGames: 4, winPercentage: 75, wins: 3, ...overrides };
}

const emptyTokens: TokenLeaderboard = { top: [], totalPlayers: 0, you: null };
const emptyGames: GameLeaderboard = { top: [], totalPlayers: 0, you: null };

function setup(tokens: TokenLeaderboard | Error, games: (GameLeaderboard | Error)[] = [emptyGames]) {
  const queue = [...games];
  const tokenLeaderboard = vi.fn(async () => {
    if (tokens instanceof Error)
      throw tokens;
    return Promise.resolve(tokens);
  });
  const gameLeaderboard = vi.fn(async (_game: string | null) => {
    const next = queue.shift()!;
    if (next instanceof Error)
      throw next;
    return Promise.resolve(next);
  });
  const onBack = vi.fn();
  const screen = renderLeaderboardsScreen({ api: { gameLeaderboard, tokenLeaderboard }, onBack });
  document.body.append(screen.element);
  const q = <T extends HTMLElement>(selector: string): T => screen.element.querySelector<T>(selector)!;
  const rows = (id: string): string[] => [...screen.element.querySelectorAll(`[data-testid=${id}-list] .standing`)].map(r => r.textContent ?? '');
  return {
    choose(value: string) {
      const select = q<HTMLSelectElement>('[data-testid=game-filter]');
      select.value = value;
      select.dispatchEvent(new Event('change'));
    },
    gameLeaderboard,
    gamesFooter: q('[data-testid=games-footer]'),
    gamesMessage: q('[data-testid=games-message]'),
    gamesRetry: q<HTMLButtonElement>('[data-testid=games-retry]'),
    gamesRows: () => rows('games'),
    onBack,
    screen,
    tokenLeaderboard,
    tokensFooter: q('[data-testid=tokens-footer]'),
    tokensMessage: q('[data-testid=tokens-message]'),
    tokensRetry: q<HTMLButtonElement>('[data-testid=tokens-retry]'),
    tokensRows: () => rows('tokens'),
  };
}

describe('words', () => {
  it('ranks the first three with a medal and the rest with a number', () => {
    expect([1, 2, 3, 4, 15].map(rankText)).toEqual(['🥇', '🥈', '🥉', '4.', '15.']);
  });

  it('words a token row as the Discord leaderboard does', () => {
    expect(tokenStandingText(token(1, 'Ann', 12_345))).toBe('🥇 Ann: 12,345 tokens');
    expect(tokenStandingText(token(16, 'Bob', 5, true))).toBe('16. Bob (you): 5 tokens');
  });

  it('words a game row with score, games, win and loss counts, win rate and profit', () => {
    expect(gameStandingLines(standing(1, 'Ann'))).toEqual(['Score: 52.40', 'Games: 4 | W/L: 3/1', 'Win rate: 75.0%', '💰 Profit: +110']);
    expect(gameStandingLines(standing(2, 'Bob', { netProfit: -1500 }))[3]).toBe('💸 Profit: -1,500');
  });

  it('offers the five games and all of them, with the names the server accepts', () => {
    expect(LEADERBOARD_GAMES.map(g => g.value)).toEqual([null, 'Slots', 'Blackjack', 'Texas Hold\'em', 'Rock Paper Scissors', 'Poker']);
    expect(LEADERBOARD_GAMES.at(-1)?.label).toBe('Poker (five-card draw)');
  });
});

describe('leaderboards screen', () => {
  it('shows the token ranking, the member\'s own row after it and the totals', async () => {
    const t = setup({ top: [token(1, 'Ann', 900), token(2, 'Unknown User', 100)], totalPlayers: 17, you: token(17, 'Me', 5, true) });

    await vi.waitFor(() => expect(t.tokensRows()).toHaveLength(3));

    expect(t.tokensRows()).toEqual(['🥇 Ann: 900 tokens', '🥈 Unknown User: 100 tokens', '17. Me (you): 5 tokens']);
    expect(t.tokensFooter.textContent).toBe('Showing top 2 out of 17 players');
    expect(t.tokenLeaderboard).toHaveBeenCalledTimes(1);
  });

  it('marks the member\'s row inside the top without a second row', async () => {
    const t = setup({ top: [token(1, 'Me', 900, true)], totalPlayers: 1, you: null });

    await vi.waitFor(() => expect(t.tokensRows()).toHaveLength(1));

    expect(t.tokensRows()[0]).toContain('(you)');
    expect(t.screen.element.querySelector('[data-testid=tokens-list] .standing')?.getAttribute('data-you')).toBe('true');
  });

  it('asks for every game at first and shows the game ranking with its fields', async () => {
    const t = setup(emptyTokens, [{ top: [standing(1, 'Ann'), standing(2, 'Me', { isYou: true })], totalPlayers: 12, you: standing(12, 'Last', { isYou: true }) }]);

    await vi.waitFor(() => expect(t.gamesRows()).toHaveLength(3));

    expect(t.gameLeaderboard).toHaveBeenCalledWith(null);
    expect(t.gamesRows()[0]).toBe('🥇 AnnScore: 52.40Games: 4 | W/L: 3/1Win rate: 75.0%💰 Profit: +110');
    expect(t.gamesRows()[1]).toContain('🥈 Me (you)');
    expect(t.gamesRows()[2]).toContain('12. Last (you)');
    expect(t.gamesFooter.textContent).toBe('Showing top 2 out of 12 players across all games');
  });

  it('asks again for the chosen game and words the footer with its name', async () => {
    const t = setup(
      emptyTokens,
      [
        { top: [standing(1, 'Ann')], totalPlayers: 3, you: null },
        { top: [standing(1, 'Bob')], totalPlayers: 5, you: null },
        emptyGames,
      ],
    );
    await vi.waitFor(() => expect(t.gamesRows()).toHaveLength(1));

    t.choose('Texas Hold\'em');
    await vi.waitFor(() => expect(t.gamesRows()[0]).toContain('Bob'));

    expect(t.gameLeaderboard).toHaveBeenLastCalledWith('Texas Hold\'em');
    expect(t.gamesFooter.textContent).toBe('Showing top 1 out of 5 Texas Hold\'em players');
    expect(t.tokenLeaderboard).toHaveBeenCalledTimes(1);

    t.choose('');
    await vi.waitFor(() => expect(t.gameLeaderboard).toHaveBeenLastCalledWith(null));
  });

  it('keeps the ranking of the last choice when an earlier answer arrives late', async () => {
    let releaseFirst: (board: GameLeaderboard) => void = () => {};
    const first = new Promise<GameLeaderboard>((resolve) => {
      releaseFirst = resolve;
    });
    const second: GameLeaderboard = { top: [standing(1, 'Second')], totalPlayers: 1, you: null };
    const calls = [first, Promise.resolve(second)];
    const gameLeaderboard = vi.fn(async (_game: string | null) => calls.shift()!);
    const screen = renderLeaderboardsScreen({ api: { gameLeaderboard, tokenLeaderboard: async () => Promise.resolve(emptyTokens) }, onBack: vi.fn() });
    document.body.append(screen.element);
    const select = screen.element.querySelector<HTMLSelectElement>('[data-testid=game-filter]')!;
    const list = screen.element.querySelector('[data-testid=games-list]')!;

    select.value = 'Slots';
    select.dispatchEvent(new Event('change'));
    await vi.waitFor(() => expect(list.textContent).toContain('Second'));
    releaseFirst({ top: [standing(1, 'First')], totalPlayers: 1, you: null });
    await Promise.resolve();
    await Promise.resolve();

    expect(list.textContent).toContain('Second');
    expect(list.textContent).not.toContain('First');
  });

  it('says so when nobody has played', async () => {
    const t = setup(emptyTokens, [emptyGames, emptyGames]);

    await vi.waitFor(() => expect(t.gamesMessage.textContent).toBe('No game data found yet. Play some casino games to generate leaderboards!'));
    expect(t.tokensMessage.textContent).toBe('No users found in the casino system yet.');

    t.choose('Slots');
    await vi.waitFor(() => expect(t.gamesMessage.textContent).toBe('No players found for Slots yet.'));
  });

  it('shows a failure of one ranking with a way to try again, without hiding the other', async () => {
    const t = setup({ top: [token(1, 'Ann', 5)], totalPlayers: 1, you: null }, [new Error('offline'), { top: [standing(1, 'Ann')], totalPlayers: 1, you: null }]);

    await vi.waitFor(() => expect(t.gamesMessage.dataset.error).toBe('true'));
    expect(t.gamesRetry.hidden).toBe(false);
    expect(t.tokensRows()).toHaveLength(1);
    t.gamesRetry.click();
    await vi.waitFor(() => expect(t.gamesRows()).toHaveLength(1));

    expect(t.gamesRetry.hidden).toBe(true);
    expect(t.gamesMessage.dataset.error).toBeUndefined();
  });

  it('words a refused call', async () => {
    const t = setup(new CallRefusedError('casino-closed'), [new CallRefusedError('unknown-game')]);

    await vi.waitFor(() => expect(t.tokensMessage.textContent).toBe('The casino is closed right now.'));
    await vi.waitFor(() => expect(t.gamesMessage.textContent).toBe('That game has no leaderboard.'));
    expect(t.tokensRetry.hidden).toBe(false);
  });

  it('goes back to the lobby', () => {
    const t = setup(emptyTokens);

    t.screen.element.querySelector<HTMLButtonElement>('.game-bar button')!.click();

    expect(t.onBack).toHaveBeenCalledTimes(1);
  });
});
