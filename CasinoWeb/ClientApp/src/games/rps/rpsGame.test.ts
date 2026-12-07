import { describe, expect, it, vi } from 'vitest';

import type { RpsApi } from '@/games/rps/rpsGame';
import type { TableSummary, TableUpdate } from '@/protocol';

import { view as pokerView, STAKES } from '@/games/poker/fixtures';
import { BET, finishedView, hand, hubState, ok, seat, view, waitingView } from '@/games/rps/fixtures';
import { choiceText, resultLines, RpsGame } from '@/games/rps/rpsGame';

const summary: TableSummary = { handRunning: false, id: 5, kind: 'rockPaperScissors', maxSeats: 2, seatsTaken: 1, stakes: BET };

function seatedState(table = view()) {
  return hubState({ tables: { allowAiSeats: false, kinds: [{ kind: 'rockPaperScissors', stakes: [BET] }], table } });
}

function setup(overrides: Partial<RpsApi> = {}) {
  const handlers: { tables: (t: TableSummary[]) => void; update: (u: TableUpdate) => void } = { tables: () => {}, update: () => {} };
  const api: RpsApi = {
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
    rpsChoose: vi.fn(async () => Promise.resolve(ok(waitingView()))),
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
  const game = new RpsGame({ api, hooks: { onBalance, onChange: () => {} }, stage });
  return { api, game, handlers, onBalance, stage };
}

describe('rock paper scissors controller', () => {
  it('lists only the Rock Paper Scissors tables and bets, and the balance', async () => {
    const poker: TableSummary = { ...summary, id: 9, kind: 'poker', stakes: STAKES };
    const { game, handlers, onBalance } = setup({
      getState: async () => Promise.resolve(hubState({ tables: { allowAiSeats: false, kinds: [{ kind: 'poker', stakes: [STAKES] }, { kind: 'rockPaperScissors', stakes: [BET] }], table: null } })),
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
    const { game, handlers } = setup({ getState: async () => Promise.resolve(seatedState(pokerView())) });

    await game.load();
    expect(game.state.phase).toBe('list');

    handlers.update({ tableId: 7, view: pokerView() });
    expect(game.state.view).toBeNull();
  });

  it('goes back to the table the member sits at when it loads', async () => {
    const { game } = setup({ getState: async () => Promise.resolve(seatedState()) });

    await game.load();

    expect(game.state.phase).toBe('table');
    expect(game.state.view?.id).toBe(5);
  });

  it('creates a table with the chosen bet', async () => {
    const { api, game } = setup();
    await game.load();

    await game.create(50);

    expect(api.tableCreate).toHaveBeenCalledWith('rockPaperScissors', 50);
    expect(game.state.phase).toBe('table');
  });

  it('words a refused sit for a bet, not for blinds', async () => {
    const { game } = setup({ tableSit: async () => Promise.resolve({ refusal: null, status: 'belowMinimum', view: null }) });
    await game.load();

    await game.sit(5);

    expect(game.state.message).toBe('Your balance is too low for this bet: you need at least one bet to sit.');
  });

  it('sends a choice the viewer is offered, on their turn, and keeps it', async () => {
    const { api, game } = setup({ getState: async () => Promise.resolve(seatedState()) });
    await game.load();

    await game.choose('paper');

    expect(api.rpsChoose).toHaveBeenCalledExactlyOnceWith('paper');
    expect(game.state.view?.turnSeat).toBe(1);
    expect(game.myChoice).toBe('paper');
  });

  it('sends no choice when it is not the viewer\'s turn or the choice is not offered', async () => {
    const { api, game } = setup({ getState: async () => Promise.resolve(seatedState(view({ rpsHand: hand({ options: ['rock'] }) }))) });
    await game.load();
    await game.choose('paper');
    const watching = setup({ getState: async () => Promise.resolve(seatedState(waitingView())) });
    await watching.game.load();
    await watching.game.choose('rock');

    expect(api.rpsChoose).not.toHaveBeenCalled();
    expect(watching.api.rpsChoose).not.toHaveBeenCalled();
  });

  it('does not keep a choice the server refused', async () => {
    const { game } = setup({
      getState: async () => Promise.resolve(seatedState()),
      rpsChoose: async () => Promise.resolve({ refusal: 'notYourTurn', status: 'refused', view: view() }),
    });
    await game.load();

    await game.choose('rock');

    expect(game.state.messageIsError).toBe(true);
    expect(game.state.message).toBe('It is not your turn.');
    expect(game.myChoice).toBeNull();
  });

  it('keeps no choice when the call failed, even if the server had it', async () => {
    const { game, handlers } = setup({
      getState: async () => Promise.resolve(seatedState()),
      rpsChoose: async () => Promise.reject(new Error('connection lost')),
    });
    await game.load();
    await game.choose('rock');
    expect(game.state.messageIsError).toBe(true);

    handlers.update({ tableId: 5, view: waitingView() });

    expect(game.myChoice).toBeNull();
  });

  it('forgets the choice of the previous hand when a new hand starts', async () => {
    const { game, handlers } = setup({ getState: async () => Promise.resolve(seatedState()) });
    await game.load();
    await game.choose('paper');
    expect(game.myChoice).toBe('paper');

    handlers.update({ tableId: 5, view: finishedView() });
    expect(game.myChoice).toBe('paper');

    handlers.update({ tableId: 5, view: view() });
    expect(game.myChoice).toBeNull();
  });

  it('asks for the balance again once the hand is paid', async () => {
    let balance = 500;
    const { game, handlers, onBalance } = setup({ getState: async () => Promise.resolve({ ...seatedState(), balance }) });
    await game.load();
    balance = 510;
    onBalance.mockClear();

    handlers.update({ tableId: 5, view: finishedView() });

    await vi.waitFor(() => expect(onBalance).toHaveBeenCalledWith(510));
  });

  it('puts a choice in words with its symbol', () => {
    expect(choiceText('rock')).toBe('✊ rock');
    expect(choiceText('paper')).toBe('✋ paper');
    expect(choiceText('scissors')).toBe('✌️ scissors');
  });

  it('puts the result in words: a line per seat', () => {
    expect(resultLines(view())).toEqual([]);
    expect(resultLines(finishedView())).toEqual([
      'You: win +10 tokens.',
      'Bob: loss -10 tokens.',
    ]);
  });

  it('words a tie and a hand a seat gave up', () => {
    const tie = view({ rpsHand: hand({ finished: true, options: null, seats: [seat(0, { chosen: true, choice: 'rock', credited: 10, result: 'tie' }), seat(1, { chosen: true, choice: 'rock', credited: 10, result: 'tie' })] }) });
    const gaveUp = view({ rpsHand: hand({ finished: true, options: null, seats: [seat(0, { chosen: true, credited: 20, result: 'win' }), seat(1, { forfeited: true, result: 'loss' })] }) });

    expect(resultLines(tie)).toEqual(['You: tie, bet back.', 'Bob: tie, bet back.']);
    expect(resultLines(gaveUp)).toEqual(['You: win +10 tokens.', 'Bob: loss -10 tokens (gave up the hand).']);
  });
});
