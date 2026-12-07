import { describe, expect, it } from 'vitest';

import { statusText } from '@/games/tables/tableGame';

describe('statusText', () => {
  it('words a refused table creation as stakes at poker and as a bet at the other games', () => {
    expect(statusText('badStakes', null)).toBe('Those stakes are not available.');
    expect(statusText('badStakes', null, 'poker')).toBe('Those stakes are not available.');
    expect(statusText('badStakes', null, 'blackjack')).toBe('That bet is not available.');
    expect(statusText('badStakes', null, 'rockPaperScissors')).toBe('That bet is not available.');
  });
});
