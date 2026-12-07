import { afterEach, describe, expect, it, vi } from 'vitest';

import type { RpsApi } from '@/games/rps/rpsGame';
import type { TableSummary, TableUpdate, TableView } from '@/protocol';

import { BET, finishedView, hand, hubState, ok, seat, view, waitingView } from '@/games/rps/fixtures';
import { renderRpsScreen } from '@/games/rps/rpsPage';

function seatedState(table: TableView | null, allowAiSeats = false) {
  return hubState({ tables: { allowAiSeats, kinds: [{ kind: 'rockPaperScissors', stakes: [BET, { ...BET, bigBlind: 50, maxCommit: 50, minBalance: 50 }] }], table } });
}

function setup(overrides: Partial<RpsApi> = {}, now = () => 1_000) {
  const handlers: { update: (u: TableUpdate) => void } = { update: () => {} };
  const api: RpsApi = {
    getState: vi.fn(async () => Promise.resolve(seatedState(null, true))),
    onReconnected: () => () => {},
    onTablesChanged: () => () => {},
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
    tablesList: vi.fn(async () => Promise.resolve<TableSummary[]>([
      { handRunning: true, id: 5, kind: 'rockPaperScissors', maxSeats: 2, seatsTaken: 2, stakes: BET },
      { handRunning: false, id: 6, kind: 'rockPaperScissors', maxSeats: 2, seatsTaken: 1, stakes: BET },
      { handRunning: false, id: 7, kind: 'blackjack', maxSeats: 6, seatsTaken: 1, stakes: BET },
    ])),
    tableUnwatch: vi.fn(async () => Promise.resolve()),
    tableWatch: vi.fn(async () => Promise.resolve(ok(view({ mySeat: null, turnSeat: null })))),
    ...overrides,
  };
  const onBack = vi.fn();
  const screen = renderRpsScreen({ api, now, onBack, onBalance: vi.fn() });
  // A form only submits while it is part of the document.
  document.body.append(screen.element);
  const $ = <T extends HTMLElement>(selector: string): T => screen.element.querySelector<T>(selector)!;
  return { $, api, handlers, onBack, screen };
}

function seatedAt(table: TableView, allowAiSeats = false) {
  return { getState: async () => Promise.resolve(seatedState(table, allowAiSeats)) };
}

describe('rock paper scissors screen', () => {
  afterEach(() => document.body.replaceChildren());

  it('lists the open Rock Paper Scissors tables with their bet, seats and state', async () => {
    const { $, screen } = setup();
    await vi.waitFor(() => expect(screen.element.querySelectorAll('.table-row')).toHaveLength(2));

    const rows = [...screen.element.querySelectorAll('.table-row .table-info')].map(e => e.textContent);
    expect(rows[0]).toBe('Table 5 · Bet 10 · 2 of 2 seats taken · hand running');
    expect(rows[1]).toBe('Table 6 · Bet 10 · 1 of 2 seats taken · waiting for a hand');
    expect($('.poker-table').hidden).toBe(true);
    expect($('[data-table="5"] [data-action=sit]').textContent).toBe('Full');
  });

  it('states the bets, the seats, the turn order, the 30 s turn and what a timeout and a leave do in its rules', async () => {
    const { $, screen } = setup();
    await vi.waitFor(() => expect(screen.element.querySelectorAll('.table-row')).toHaveLength(2));
    const rules = $('.paytable');

    expect(rules.querySelector('summary')?.textContent).toBe('Rules');
    expect(rules.textContent).toContain('one bet per hand (10, 50 or 250)');
    expect(rules.textContent).toContain('Seats: 2 per table');
    expect(rules.textContent).toContain('one seat per member across all tables');
    expect(rules.textContent).toContain('the player who chooses first changes every hand');
    expect(rules.textContent).toContain('hidden from everyone, you included, until both players have chosen');
    expect(rules.textContent).toContain('A win pays both bets, a tie gives each player their bet back');
    expect(rules.textContent).toContain('You have 30 seconds to choose. If your turn runs out you lose the hand');
    expect(rules.textContent).toContain('Leaving the table during a hand loses it');
  });

  it('opens a table with the chosen bet and shows it', async () => {
    const { $, api, screen } = setup();
    await vi.waitFor(() => expect($<HTMLSelectElement>('[data-testid=stakes]').options).toHaveLength(2));
    expect([...$<HTMLSelectElement>('[data-testid=stakes]').options].map(o => o.textContent)).toEqual([
      'Bet 10 (needs 10 tokens to sit)',
      'Bet 50 (needs 50 tokens to sit)',
    ]);

    $<HTMLSelectElement>('[data-testid=stakes]').value = '50';
    $<HTMLButtonElement>('[data-testid=create]').click();
    await vi.waitFor(() => expect($('.poker-table').hidden).toBe(false));

    expect(api.tableCreate).toHaveBeenCalledWith('rockPaperScissors', 50);
    expect(screen.element.querySelector<HTMLElement>('.tables-view')!.hidden).toBe(true);
    expect($('[data-testid=info]').textContent).toBe('Table 5 · Bet 10');
  });

  it('shows the seats, whose turn it is and the three choices when it is the member\'s', async () => {
    const { $, screen } = setup(seatedAt(view()));
    await vi.waitFor(() => expect($('.poker-table').hidden).toBe(false));

    const seats = [...screen.element.querySelectorAll('[data-testid=seats] li')].map(e => e.textContent);
    expect(seats).toEqual(['Seat 1: Ada (you) · to choose', 'Seat 2: Bob']);
    expect($('[data-testid=turn]').textContent).toBe('Your turn to choose: 30 s left');
    expect([...screen.element.querySelectorAll<HTMLButtonElement>('.poker-controls [data-choice]')].map(b => b.textContent)).toEqual(['✊ Rock', '✋ Paper', '✌️ Scissors']);
    expect([...screen.element.querySelectorAll('[data-testid=hands] li')].map(e => e.textContent)).toEqual(['…You: has not chosen yet', '…Bob: has not chosen yet']);
  });

  it('sends the choice made', async () => {
    const { $, api } = setup(seatedAt(view()));
    await vi.waitFor(() => expect($('.poker-controls').hidden).toBe(false));

    $<HTMLButtonElement>('[data-choice=scissors]').click();

    await vi.waitFor(() => expect(api.rpsChoose).toHaveBeenCalledWith('scissors'));
  });

  it('shows the member\'s own choice as hidden to the other seat until both chose, without a choice from the server', async () => {
    const { $, api, screen } = setup(seatedAt(view()));
    await vi.waitFor(() => expect($('.poker-controls').hidden).toBe(false));
    $<HTMLButtonElement>('[data-choice=paper]').click();
    await vi.waitFor(() => expect(api.rpsChoose).toHaveBeenCalled());

    await vi.waitFor(() => expect([...screen.element.querySelectorAll('[data-testid=hands] li')].map(e => e.textContent)).toEqual(['?You: ✋ paper, hidden until both have chosen', '…Bob: has not chosen yet']));
    expect($('.poker-controls').hidden).toBe(true);
    expect($('[data-testid=turn]').textContent).toBe('Waiting for Bob to choose: 30 s left');
    expect(screen.element.textContent).not.toContain('Bob: rock');
  });

  it('does not show a choice for a seat that chose, before both did', async () => {
    const { $, screen } = setup(seatedAt(view({ mySeat: 1, rpsHand: hand({ options: ['rock'], seats: [seat(0, { chosen: true }), seat(1)] }), turnSeat: 1 })));
    await vi.waitFor(() => expect($('.poker-table').hidden).toBe(false));

    expect([...screen.element.querySelectorAll('[data-testid=hands] li')].map(e => e.textContent)).toEqual(['?Ada: chose, hidden until both have chosen', '…You: has not chosen yet']);
    expect($('[data-testid=seats]').textContent).toContain('Ada · has chosen');
  });

  it('shows both hands in words and symbols, the result of each seat and the next deal once both chose', async () => {
    const { $, screen } = setup(seatedAt(finishedView()));
    await vi.waitFor(() => expect($('.poker-table').hidden).toBe(false));

    expect([...screen.element.querySelectorAll('[data-testid=hands] li')].map(e => e.textContent)).toEqual(['✋You: paper', '✊Bob: rock']);
    expect([...screen.element.querySelectorAll('[data-testid=results] li')].map(e => e.textContent)).toEqual(['You: win +10 tokens.', 'Bob: loss -10 tokens.']);
    expect($('[data-testid=turn]').textContent).toBe('Next hand in 5 s');
    expect($('.poker-controls').hidden).toBe(true);
  });

  it('says when a seat gave up the hand', async () => {
    const gaveUp = view({
      handRunning: false,
      rpsHand: hand({ finished: true, options: null, seats: [seat(0, { chosen: true, credited: 20, result: 'win' }), seat(1, { forfeited: true, result: 'loss' })] }),
      turnSeat: null,
    });
    const { screen, $ } = setup(seatedAt(gaveUp));
    await vi.waitFor(() => expect($('.poker-table').hidden).toBe(false));

    expect([...screen.element.querySelectorAll('[data-testid=hands] li')].map(e => e.textContent)).toEqual(['?You: chose, not revealed because the hand ended early', '✖Bob: gave up the hand']);
    expect([...screen.element.querySelectorAll('[data-testid=results] li')].map(e => e.textContent)).toEqual(['You: win +10 tokens.', 'Bob: loss -10 tokens (gave up the hand).']);
  });

  it('says a seat did not need to choose when the seat chosen first gave up', async () => {
    const gaveUp = view({
      handRunning: false,
      rpsHand: hand({ finished: true, options: null, seats: [seat(0, { forfeited: true, result: 'loss' }), seat(1, { credited: 20, result: 'win' })] }),
      turnSeat: null,
    });
    const { screen, $ } = setup(seatedAt(gaveUp));
    await vi.waitFor(() => expect($('.poker-table').hidden).toBe(false));

    expect([...screen.element.querySelectorAll('[data-testid=hands] li')].map(e => e.textContent)).toEqual(['✖You: gave up the hand', '–Bob: did not need to choose']);
  });

  it('says what a table waits for between hands', async () => {
    const alone = view({ handRunning: false, rpsHand: null, seats: [{ away: false, isAi: false, name: 'Ada', seat: 0 }], turnSeat: null, turnSecondsLeft: null });
    const { $ } = setup(seatedAt(alone));
    await vi.waitFor(() => expect($('[data-testid=turn]').textContent).toBe('Waiting for a second player. Both players need 10 tokens.'));
  });

  it('adds an AI seat only where the server allows it, and leaves the table', async () => {
    const { $, api } = setup(seatedAt(view(), true));
    await vi.waitFor(() => expect($('.poker-table').hidden).toBe(false));
    expect($('.presets').hidden).toBe(false);

    $<HTMLButtonElement>('[data-testid=add-ai]').click();
    await vi.waitFor(() => expect(api.tableAddAi).toHaveBeenCalled());
    await vi.waitFor(() => expect($<HTMLButtonElement>('[data-testid=leave]').disabled).toBe(false));
    $<HTMLButtonElement>('[data-testid=leave]').click();
    await vi.waitFor(() => expect(api.tableLeave).toHaveBeenCalled());
    await vi.waitFor(() => expect($('.poker-table').hidden).toBe(true));
  });

  it('follows the views the server pushes', async () => {
    const { $, handlers } = setup(seatedAt(view()));
    await vi.waitFor(() => expect($('.poker-controls').hidden).toBe(false));

    handlers.update({ tableId: 5, view: finishedView() });

    await vi.waitFor(() => expect($('[data-testid=turn]').textContent).toBe('Next hand in 5 s'));
  });
});
