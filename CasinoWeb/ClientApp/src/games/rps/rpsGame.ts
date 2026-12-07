import type { TableApi, TableGameDeps, TableViewState } from '@/games/tables/tableGame';
import type { RpsChoice, TableCall, TableView } from '@/protocol';

import { formatTokens } from '@/games/slots/slotsGame';
import { seatName, TableGame } from '@/games/tables/tableGame';

/** The hub calls and pushes the Rock Paper Scissors controller uses; `CasinoApi` provides them. */
export interface RpsApi extends TableApi {
  rpsChoose: (choice: RpsChoice) => Promise<TableCall>;
}

/** The choices in the order the buttons show them, with the symbol that goes with each word. */
export const CHOICES: readonly { choice: RpsChoice; label: string; symbol: string }[] = [
  { choice: 'rock', label: 'Rock', symbol: '✊' },
  { choice: 'paper', label: 'Paper', symbol: '✋' },
  { choice: 'scissors', label: 'Scissors', symbol: '✌️' },
];

/** A choice in words with its symbol, such as `✊ rock`. */
export function choiceText(choice: RpsChoice): string {
  const found = CHOICES.find(c => c.choice === choice);
  return `${found?.symbol ?? ''} ${choice}`.trim();
}

/** The result of a finished hand in words, a line per seat, so nothing rests on the symbols alone. Empty while the hand runs. */
export function resultLines(view: TableView): string[] {
  const hand = view.rpsHand;
  if (!hand?.finished)
    return [];
  return hand.seats.map((seat) => {
    const net = seat.credited - seat.bet;
    let outcome = 'tie, bet back';
    if (seat.result === 'win')
      outcome = `win +${formatTokens(net)} tokens`;
    else if (seat.result === 'loss')
      outcome = `loss ${formatTokens(net)} tokens`;
    const gaveUp = seat.forfeited ? ' (gave up the hand)' : '';
    return `${seatName(view, seat.seat)}: ${outcome}${gaveUp}.`;
  });
}

/** Rock Paper Scissors at a table: the table plumbing of `TableGame` and the player's choice. */
export class RpsGame extends TableGame {
  private readonly rpsApi: RpsApi;
  private chosen: RpsChoice | null = null;
  private handWasRunning = false;

  constructor(deps: Omit<TableGameDeps, 'api' | 'kind'> & { api: RpsApi }) {
    // The tracker runs before the page's own change hook so that a page never draws the previous hand's choice.
    let trackHand = (_state: Readonly<TableViewState>): void => {};
    super({
      ...deps,
      hooks: {
        ...deps.hooks,
        onChange: (state) => {
          trackHand(state);
          deps.hooks.onChange(state);
        },
      },
      kind: 'rockPaperScissors',
    });
    this.rpsApi = deps.api;
    trackHand = state => this.trackHand(state);
  }

  /**
   * What the member chose this hand. The server shows nobody a choice before both have chosen, the chooser included, and
   * never after a hand that ended by a forfeit, so the page keeps it to show the member meanwhile.
   */
  get myChoice(): RpsChoice | null {
    return this.chosen;
  }

  /** The choice belongs to the hand it was made in: a hand that starts after the previous one ended or the table was left forgets it. */
  private trackHand({ view }: Readonly<TableViewState>): void {
    const running = !!view?.rpsHand && !view.rpsHand.finished;
    if (running && !this.handWasRunning)
      this.chosen = null;
    this.handWasRunning = running;
  }

  async choose(choice: RpsChoice): Promise<void> {
    const { view } = this.state;
    const options = view?.rpsHand?.options;
    if (!view || !options || view.turnSeat !== view.mySeat || !options.includes(choice) || this.state.busy)
      return;
    this.chosen = choice;
    await this.callTable(async () => this.rpsApi.rpsChoose(choice));
    // A refused choice was not made. After a call that failed, the server may have it: the next view says (`chosen`), and the
    // page then shows the seat as having chosen, as after a reload.
    if (this.state.messageIsError)
      this.chosen = null;
  }
}
