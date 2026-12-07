import { afterEach, describe, expect, it, vi } from 'vitest';

import type { BlackjackTableApi } from '@/games/blackjackTable/blackjackTableGame';
import type { TableStage } from '@/games/tables/tableGame';
import type { TableSummary, TableUpdate, TableView } from '@/protocol';

import { renderBlackjackTableScreen } from '@/games/blackjackTable/blackjackTablePage';
import { BET, finishedView, hand, hubState, ok, view } from '@/games/blackjackTable/fixtures';

function seatedState(table: TableView | null, allowAiSeats = false) {
  return hubState({ tables: { allowAiSeats, kinds: [{ kind: 'blackjack', stakes: [BET, { ...BET, bigBlind: 50, maxCommit: 100, minBalance: 50 }] }], table } });
}

function setup(overrides: Partial<BlackjackTableApi> = {}, now = () => 1_000) {
  const handlers: { update: (u: TableUpdate) => void } = { update: () => {} };
  const api: BlackjackTableApi = {
    blackjackTableAct: vi.fn(async () => Promise.resolve(ok(view({ turnSeat: 1 })))),
    getState: vi.fn(async () => Promise.resolve(seatedState(null, true))),
    onReconnected: () => () => {},
    onTablesChanged: () => () => {},
    onTableUpdated: (handler) => {
      handlers.update = handler;
      return () => {};
    },
    tableAddAi: vi.fn(async () => Promise.resolve(ok(view()))),
    tableCreate: vi.fn(async () => Promise.resolve(ok(view()))),
    tableLeave: vi.fn(async () => Promise.resolve(ok(null))),
    tableRemoveAi: vi.fn(async () => Promise.resolve(ok(view()))),
    tableSit: vi.fn(async () => Promise.resolve(ok(view()))),
    tablesList: vi.fn(async () => Promise.resolve<TableSummary[]>([
      { handRunning: true, id: 4, kind: 'blackjack', maxSeats: 6, seatsTaken: 2, stakes: BET },
      { handRunning: false, id: 5, kind: 'blackjack', maxSeats: 6, seatsTaken: 6, stakes: BET },
      { handRunning: false, id: 6, kind: 'poker', maxSeats: 6, seatsTaken: 1, stakes: { bigBlind: 2, maxCommit: 200, minBalance: 20, smallBlind: 1 } },
    ])),
    tableUnwatch: vi.fn(async () => Promise.resolve()),
    tableWatch: vi.fn(async () => Promise.resolve(ok(view({ mySeat: null, turnSeat: null })))),
    ...overrides,
  };
  const stage: TableStage = { show: vi.fn() };
  const mountStage = vi.fn(async () => Promise.resolve({ destroy: vi.fn(), stage }));
  const onBack = vi.fn();
  const screen = renderBlackjackTableScreen({ api, mountStage, now, onBack, onBalance: vi.fn() });
  // A form only submits while it is part of the document.
  document.body.append(screen.element);
  const $ = <T extends HTMLElement>(selector: string): T => screen.element.querySelector<T>(selector)!;
  return { $, api, handlers, mountStage, onBack, screen, stage };
}

function seatedAt(table: TableView, allowAiSeats = false) {
  return { getState: async () => Promise.resolve(seatedState(table, allowAiSeats)) };
}

describe('blackjack tables screen', () => {
  afterEach(() => document.body.replaceChildren());

  it('lists the open blackjack tables with their bet, seats and state, and no table yet', async () => {
    const { $, mountStage, screen } = setup();
    await vi.waitFor(() => expect(screen.element.querySelectorAll('.table-row')).toHaveLength(2));

    const rows = [...screen.element.querySelectorAll('.table-row .table-info')].map(e => e.textContent);
    expect(rows[0]).toBe('Table 4 · Bet 10 · 2 of 6 seats taken · hand running');
    expect(rows[1]).toContain('waiting for a hand');
    expect($('.poker-table').hidden).toBe(true);
    expect($('[data-table="5"] [data-action=sit]').textContent).toBe('Full');
    expect(mountStage).not.toHaveBeenCalled();
  });

  it('states the payouts, the double down, the bets, the seats, the 30 s turn and what a timeout and a leave do in its rules', async () => {
    const { $, screen } = setup();
    await vi.waitFor(() => expect(screen.element.querySelectorAll('.table-row')).toHaveLength(2));
    const rules = $('.paytable');

    expect(rules.querySelector('summary')?.textContent).toBe('Rules');
    expect(rules.textContent).toContain('A win pays 2× your bet');
    expect(rules.textContent).toContain('a tie gives your bet back');
    expect(rules.textContent).toContain('pays 1:1');
    expect(rules.textContent).toContain('Double down: bet as much again, take exactly one more card, then stand');
    expect(rules.textContent).toContain('hits on a soft 17');
    expect(rules.textContent).toContain('one bet per hand (10, 50 or 250)');
    expect(rules.textContent).toContain('Seats: 6 per table');
    expect(rules.textContent).toContain('one seat per member across all tables');
    expect(rules.textContent).toContain('Turn order: players act one after another in seat order');
    expect(rules.textContent).toContain('You have 30 seconds per move. On a timeout you stand');
    expect(rules.textContent).toContain('Leaving the table during a hand stands your hand');
  });

  it('opens a table with the chosen bet and shows it', async () => {
    const { $, api, mountStage, screen } = setup();
    await vi.waitFor(() => expect($<HTMLSelectElement>('[data-testid=stakes]').options).toHaveLength(2));
    expect([...$<HTMLSelectElement>('[data-testid=stakes]').options].map(o => o.textContent)).toEqual([
      'Bet 10 (needs 10 tokens to sit, up to 20 per hand with a double down)',
      'Bet 50 (needs 50 tokens to sit, up to 100 per hand with a double down)',
    ]);

    $<HTMLSelectElement>('[data-testid=stakes]').value = '50';
    $<HTMLButtonElement>('[data-testid=create]').click();
    await vi.waitFor(() => expect($('.poker-table').hidden).toBe(false));

    expect(api.tableCreate).toHaveBeenCalledWith('blackjack', 50);
    expect(screen.element.querySelector<HTMLElement>('.tables-view')!.hidden).toBe(true);
    expect($('[data-testid=info]').textContent).toBe('Table 4 · Bet 10');
    expect(mountStage).toHaveBeenCalledTimes(1);
  });

  it('shows the dealer with one card face down, the seats and the member\'s turn in words', async () => {
    const { $, screen } = setup(seatedAt(view()));
    await vi.waitFor(() => expect($('.poker-table').hidden).toBe(false));

    expect($('[data-testid=dealer]').textContent).toBe('Dealer: K♣ and one card face down (10 + ?)');
    const seats = [...screen.element.querySelectorAll('[data-testid=seats] li')].map(e => e.textContent);
    expect(seats[0]).toBe('Seat 1: Ada (you) · to act · bet 10 · cards 9♠ 5♥ (14)');
    expect(seats[1]).toBe('Seat 2: Bob · stands · bet 10 · cards 10♦ 7♣ (17)');
    expect(seats[2]).toBe('Seat 3: empty');
    expect($('[data-testid=turn]').textContent).toBe('Your turn: 30 s left');
  });

  it('offers hit, stand and double down on the member\'s turn and sends them', async () => {
    const { $, api } = setup(seatedAt(view()));
    await vi.waitFor(() => expect($('.poker-controls').hidden).toBe(false));

    expect([...document.querySelectorAll<HTMLButtonElement>('.poker-controls [data-action]')].filter(b => b.hidden === false).map(b => b.dataset.action)).toEqual(['hit', 'stand', 'doubleDown']);
    expect($('[data-action=doubleDown]').textContent).toBe('Double down (+10)');

    $<HTMLButtonElement>('[data-action=stand]').click();
    await vi.waitFor(() => expect(api.blackjackTableAct).toHaveBeenCalledWith('stand'));
  });

  it('hides the moves while another seat acts, and says whose turn it is', async () => {
    const { $ } = setup(seatedAt(view({ blackjackHand: hand({ options: null }), turnSeat: 1 })));
    await vi.waitFor(() => expect($('.poker-table').hidden).toBe(false));

    expect($('.poker-controls').hidden).toBe(true);
    expect($('[data-testid=turn]').textContent).toBe('Waiting for Bob: 30 s left');
  });

  it('shows the finished hand: the dealer\'s cards, the result of each seat and the next deal', async () => {
    const { $, screen } = setup(seatedAt(finishedView()));
    await vi.waitFor(() => expect($('.poker-table').hidden).toBe(false));

    expect($('[data-testid=dealer]').textContent).toBe('Dealer: K♣ 9♥ (19)');
    expect([...screen.element.querySelectorAll('[data-testid=results] li')].map(e => e.textContent)).toEqual([
      'You: Q♠ K♥ (20), win +10 tokens.',
      'Bob: 10♦ 7♣ (17), loss -10 tokens.',
    ]);
    expect($('[data-testid=turn]').textContent).toBe('Next hand in 5 s');
    expect($('.poker-controls').hidden).toBe(true);
  });

  it('says when the dealer went bust', async () => {
    const dealerBust = view({ blackjackHand: hand({ dealer: [{ rank: 'K', suit: 'clubs' }, { rank: '7', suit: 'hearts' }, { rank: '9', suit: 'hearts' }], dealerValue: 26, finished: true, options: null }), turnSeat: null, turnSecondsLeft: null });
    const { $ } = setup(seatedAt(dealerBust));
    await vi.waitFor(() => expect($('[data-testid=dealer]').textContent).toBe('Dealer: K♣ 7♥ 9♥ (26) bust'));
  });

  it('says what a table waits for between hands', async () => {
    const { $ } = setup(seatedAt(view({ blackjackHand: null, handRunning: false, turnSeat: null, turnSecondsLeft: null })));
    await vi.waitFor(() => expect($('.poker-table').hidden).toBe(false));

    expect($('[data-testid=turn]').textContent).toBe('Waiting for players: at least one seated player with 10 tokens.');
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

    handlers.update({ tableId: 4, view: finishedView() });

    await vi.waitFor(() => expect($('[data-testid=dealer]').textContent).toBe('Dealer: K♣ 9♥ (19)'));
  });
});
