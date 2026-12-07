import type { HubState, RpsHand, RpsSeat, Stakes, TableCall, TableView } from '@/protocol';

/** Table views for the tests of the Rock Paper Scissors controller and page. */

export const BET: Stakes = { bigBlind: 10, maxCommit: 10, minBalance: 10, smallBlind: 0 };

export function seat(number: number, overrides: Partial<RpsSeat> = {}): RpsSeat {
  return { bet: 10, chosen: false, choice: null, credited: 0, forfeited: false, result: null, seat: number, ...overrides };
}

/** Seat 0 chooses first and has not chosen yet. */
export function hand(overrides: Partial<RpsHand> = {}): RpsHand {
  return {
    finished: false,
    firstSeat: 0,
    options: ['rock', 'paper', 'scissors'],
    seats: [seat(0), seat(1)],
    ...overrides,
  };
}

/** Seat 0 is the viewer, seat 1 is Bob; a hand runs and it is the viewer's turn to choose. */
export function view(overrides: Partial<TableView> = {}): TableView {
  return {
    blackjackHand: null,
    hand: null,
    handRunning: true,
    id: 5,
    kind: 'rockPaperScissors',
    maxSeats: 2,
    mySeat: 0,
    nextHandSecondsLeft: null,
    rpsHand: hand(),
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

/** The viewer chose; Bob has to choose, and nobody sees the viewer's choice. */
export function waitingView(): TableView {
  return view({
    rpsHand: hand({ options: null, seats: [seat(0, { chosen: true }), seat(1)] }),
    turnSeat: 1,
  });
}

/** Both chose: the viewer's paper beats Bob's rock. */
export function finishedView(): TableView {
  return view({
    handRunning: false,
    nextHandSecondsLeft: 5,
    rpsHand: hand({
      finished: true,
      options: null,
      seats: [
        seat(0, { chosen: true, choice: 'paper', credited: 20, result: 'win' }),
        seat(1, { chosen: true, choice: 'rock', result: 'loss' }),
      ],
    }),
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
    tables: { allowAiSeats: false, kinds: [{ kind: 'rockPaperScissors', stakes: [BET] }], table: null },
    ...overrides,
  };
}
