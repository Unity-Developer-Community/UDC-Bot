import { describe, expect, it, vi } from 'vitest';

import type { BlackjackTableApi } from '@/games/blackjackTable/blackjackTableGame';
import type { TableSummary, TableUpdate } from '@/protocol';

import { BlackjackTableGame, resultLines } from '@/games/blackjackTable/blackjackTableGame';
import { BET, finishedView, hand, hubState, ok, view } from '@/games/blackjackTable/fixtures';
import { view as pokerView, STAKES } from '@/games/poker/fixtures';

const summary: TableSummary = { handRunning: false, id: 4, kind: 'blackjack', maxSeats: 6, seatsTaken: 1, stakes: BET };

function setup(overrides: Partial<BlackjackTableApi> = {}) {
  const handlers: { tables: (t: TableSummary[]) => void; update: (u: TableUpdate) => void } = { tables: () => {}, update: () => {} };
  const api: BlackjackTableApi = {
    blackjackTableAct: vi.fn(async () => Promise.resolve(ok(view({ turnSeat: 1 })))),
    getState: vi.fn(async () => Promise.resolve(hubState())),
    onReconnected: () => () => {},
    onTablesChanged: (handler) => {
      handlers.tables = handler;
      return () => {};
    },
    onTableUpdated: (handler) => {
      handlers.update = handler;
      return () => {};
    },
    tableAddAi: vi.fn(async () => Promise.resolve(ok(view()))),
    tableCreate: vi.fn(async () => Promise.resolve(ok(view()))),
    tableLeave: vi.fn(async () => Promise.resolve(ok(null))),
    tableRemoveAi: vi.fn(async () => Promise.resolve(ok(view()))),
    tableSit: vi.fn(async () => Promise.resolve(ok(view()))),
    tablesList: vi.fn(async () => Promise.resolve([summary])),
    tableUnwatch: vi.fn(async () => Promise.resolve()),
    tableWatch: vi.fn(async () => Promise.resolve(ok(view({ mySeat: null, turnSeat: null })))),
    ...overrides,
  };
  const stage = { show: vi.fn() };
  const onBalance = vi.fn();
  const game = new BlackjackTableGame({ api, hooks: { onBalance, onChange: () => {} }, stage });
  return { api, game, handlers, onBalance, stage };
}

describe('blackjack table controller', () => {
  it('lists only the blackjack tables and bets, and the balance', async () => {
    const poker: TableSummary = { ...summary, id: 9, kind: 'poker', stakes: STAKES };
    const { game, handlers, onBalance } = setup({
      getState: async () => Promise.resolve(hubState({ tables: { allowAiSeats: false, kinds: [{ kind: 'poker', stakes: [STAKES] }, { kind: 'blackjack', stakes: [BET] }], table: null } })),
      tablesList: async () => Promise.resolve([poker, summary]),
    });

    await game.load();
    expect(game.state.phase).toBe('list');
    expect(game.state.tables).toEqual([summary]);
    expect(game.state.stakes).toEqual([BET]);
    expect(onBalance).toHaveBeenCalledWith(500);

    handlers.tables([poker]);
    expect(game.state.tables).toEqual([]);
  });

  it('leaves the table of another game to that game and ignores its pushes', async () => {
    const { game, handlers } = setup({
      getState: async () => Promise.resolve(hubState({ tables: { allowAiSeats: false, kinds: [{ kind: 'blackjack', stakes: [BET] }], table: pokerView() } })),
    });

    await game.load();
    expect(game.state.phase).toBe('list');

    handlers.update({ tableId: 7, view: pokerView() });
    expect(game.state.view).toBeNull();
  });

  it('goes back to the blackjack table the member sits at when it loads', async () => {
    const { game, stage } = setup({
      getState: async () => Promise.resolve(hubState({ tables: { allowAiSeats: false, kinds: [{ kind: 'blackjack', stakes: [BET] }], table: view() } })),
    });

    await game.load();

    expect(game.state.phase).toBe('table');
    expect(stage.show).toHaveBeenCalledWith(expect.objectContaining({ id: 4 }));
  });

  it('creates a blackjack table with the chosen bet', async () => {
    const { api, game } = setup();
    await game.load();

    await game.create(10);

    expect(api.tableCreate).toHaveBeenCalledWith('blackjack', 10);
    expect(game.state.phase).toBe('table');
  });

  it('words a refused sit for a bet, not for blinds', async () => {
    const { game } = setup({ tableSit: async () => Promise.resolve({ refusal: null, status: 'belowMinimum', view: null }) });
    await game.load();

    await game.sit(4);

    expect(game.state.message).toBe('Your balance is too low for this bet: you need at least one bet to sit.');
  });

  it('sends a move the viewer is offered, on their turn', async () => {
    const { api, game } = setup({
      getState: async () => Promise.resolve(hubState({ tables: { allowAiSeats: false, kinds: [{ kind: 'blackjack', stakes: [BET] }], table: view() } })),
    });
    await game.load();

    await game.act('hit');

    expect(api.blackjackTableAct).toHaveBeenCalledExactlyOnceWith('hit');
    expect(game.state.view?.turnSeat).toBe(1);
  });

  it('sends no move when it is not the viewer\'s turn or the move is not offered', async () => {
    const { api, game } = setup({
      getState: async () => Promise.resolve(hubState({ tables: { allowAiSeats: false, kinds: [{ kind: 'blackjack', stakes: [BET] }], table: view({ blackjackHand: hand({ options: ['hit', 'stand'] }) }) } })),
    });
    await game.load();
    await game.act('doubleDown');
    const watching = setup({
      getState: async () => Promise.resolve(hubState({ tables: { allowAiSeats: false, kinds: [{ kind: 'blackjack', stakes: [BET] }], table: view({ blackjackHand: hand({ options: null }), turnSeat: 1 }) } })),
    });
    await watching.game.load();
    await watching.game.act('hit');

    expect(api.blackjackTableAct).not.toHaveBeenCalled();
    expect(watching.api.blackjackTableAct).not.toHaveBeenCalled();
  });

  it('shows the reason a move was refused and keeps the table', async () => {
    const { game } = setup({
      blackjackTableAct: async () => Promise.resolve({ refusal: 'insufficientBalance', status: 'refused', view: view() }),
      getState: async () => Promise.resolve(hubState({ tables: { allowAiSeats: false, kinds: [{ kind: 'blackjack', stakes: [BET] }], table: view() } })),
    });
    await game.load();

    await game.act('doubleDown');

    expect(game.state.phase).toBe('table');
    expect(game.state.messageIsError).toBe(true);
    expect(game.state.message).toBe('Your balance does not cover a second bet, so you cannot double down. Choose again.');
  });

  it('asks for the balance again once the hand is paid', async () => {
    let balance = 500;
    const { game, handlers, onBalance } = setup({
      getState: async () => Promise.resolve(hubState({ balance, tables: { allowAiSeats: false, kinds: [{ kind: 'blackjack', stakes: [BET] }], table: view() } })),
    });
    await game.load();
    balance = 520;
    onBalance.mockClear();

    handlers.update({ tableId: 4, view: finishedView() });

    await vi.waitFor(() => expect(onBalance).toHaveBeenCalledWith(520));
  });

  it('puts the hand in words: a line per seat with its result', () => {
    expect(resultLines(view())).toEqual([]);
    expect(resultLines(finishedView())).toEqual([
      'You: Q♠ K♥ (20), win +10 tokens.',
      'Bob: 10♦ 7♣ (17), loss -10 tokens.',
    ]);
  });

  it('words a tie, a bust and a blackjack', () => {
    const lines = resultLines(view({
      blackjackHand: hand({
        dealer: [{ rank: 'K', suit: 'clubs' }, { rank: '7', suit: 'hearts' }, { rank: '9', suit: 'hearts' }],
        dealerValue: 26,
        finished: true,
        options: null,
        seats: [
          { ...hand().seats[0]!, blackjack: true, cards: [{ rank: 'A', suit: 'spades' }, { rank: 'K', suit: 'hearts' }], credited: 20, result: 'win', value: 21 },
          { ...hand().seats[1]!, busted: true, cards: [{ rank: '10', suit: 'diamonds' }, { rank: '7', suit: 'clubs' }, { rank: '9', suit: 'clubs' }], credited: 0, result: 'loss', value: 26 },
          { ...hand().seats[1]!, bet: 20, credited: 20, result: 'tie', seat: 2 },
        ],
      }),
    }));

    expect(lines).toEqual([
      'You: A♠ K♥ (21) blackjack, win +10 tokens.',
      'Bob: 10♦ 7♣ 9♣ (26) bust, loss -10 tokens.',
      'Seat 3: 10♦ 7♣ (17), even, bet back.',
    ]);
  });
});
