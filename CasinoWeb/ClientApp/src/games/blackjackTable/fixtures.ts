import type { BlackjackTableHand, BlackjackTableSeat, HubState, Stakes, TableCall, TableView } from '@/protocol';

/** Table views for the tests of the blackjack table controller and page. */

export const BET: Stakes = { bigBlind: 10, maxCommit: 20, minBalance: 10, smallBlind: 0 };

export function seat(number: number, overrides: Partial<BlackjackTableSeat> = {}): BlackjackTableSeat {
  return {
    bet: 10,
    blackjack: false,
    busted: false,
    cards: [{ rank: '9', suit: 'spades' }, { rank: '5', suit: 'hearts' }],
    credited: 0,
    result: null,
    seat: number,
    stood: false,
    value: 14,
    ...overrides,
  };
}

/** The dealer shows a king; the second card is face down. */
export function hand(overrides: Partial<BlackjackTableHand> = {}): BlackjackTableHand {
  return {
    dealer: [{ rank: 'K', suit: 'clubs' }],
    dealerValue: 10,
    finished: false,
    options: ['hit', 'stand', 'doubleDown'],
    seats: [seat(0), seat(1, { cards: [{ rank: '10', suit: 'diamonds' }, { rank: '7', suit: 'clubs' }], stood: true, value: 17 })],
    ...overrides,
  };
}

/** Seat 0 is the viewer, seat 1 is Bob; a hand runs and it is the viewer's turn. */
export function view(overrides: Partial<TableView> = {}): TableView {
  return {
    blackjackHand: hand(),
    hand: null,
    handRunning: true,
    id: 4,
    kind: 'blackjack',
    maxSeats: 6,
    mySeat: 0,
    nextHandSecondsLeft: null,
    rpsHand: null,
    seats: [
      { away: false, isAi: false, name: 'Ada', seat: 0 },
      { away: false, isAi: false, name: 'Bob', seat: 1 },
    ],
    stakes: BET,
    turnSeat: 0,
    turnSecondsLeft: 30,
    ...overrides,
  };
}

/** The dealer drew to 19: the viewer (20) won, Bob (17) lost. */
export function finishedView(): TableView {
  return view({
    blackjackHand: hand({
      dealer: [{ rank: 'K', suit: 'clubs' }, { rank: '9', suit: 'hearts' }],
      dealerValue: 19,
      finished: true,
      options: null,
      seats: [
        seat(0, { cards: [{ rank: 'Q', suit: 'spades' }, { rank: 'K', suit: 'hearts' }], credited: 20, result: 'win', stood: true, value: 20 }),
        seat(1, { cards: [{ rank: '10', suit: 'diamonds' }, { rank: '7', suit: 'clubs' }], credited: 0, result: 'loss', stood: true, value: 17 }),
      ],
    }),
    handRunning: false,
    nextHandSecondsLeft: 5,
    turnSecondsLeft: null,
    turnSeat: null,
  });
}

export function ok(tableView: TableView | null): TableCall {
  return { refusal: null, status: 'ok', view: tableView };
}

export function hubState(overrides: Partial<HubState> = {}): HubState {
  return {
    balance: 500,
    blackjack: { hand: null, minBet: 1 },
    casinoEnabled: true,
    slots: { maxBet: 100, minBet: 1, paytable: [], potTokens: 0, reels: [] },
    tables: { allowAiSeats: false, kinds: [{ kind: 'blackjack', stakes: [BET] }], table: null },
    ...overrides,
  };
}
