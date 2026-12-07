import type { TableApi, TableGameDeps } from '@/games/tables/tableGame';
import type { BlackjackAction, Card, TableCall, TableView } from '@/protocol';

import { cardLabel } from '@/games/cards/cardText';
import { formatTokens } from '@/games/slots/slotsGame';
import { seatName, TableGame } from '@/games/tables/tableGame';

/** The hub calls and pushes the blackjack table controller uses; `CasinoApi` provides them. */
export interface BlackjackTableApi extends TableApi {
  blackjackTableAct: (action: BlackjackAction) => Promise<TableCall>;
}

/** The cards of a hand in words with their value, such as `5♠ 9♥ (14)`. */
export function handText(cards: Card[], value: number): string {
  return `${cards.map(cardLabel).join(' ')} (${value})`;
}

/** The result of a finished hand in words, a line per seat (the dealer's hand is on the line above the seats), so nothing rests on the drawing alone. Empty while the hand runs. */
export function resultLines(view: TableView): string[] {
  const hand = view.blackjackHand;
  if (!hand?.finished)
    return [];
  const lines: string[] = [];
  for (const seat of hand.seats) {
    const net = seat.credited - seat.bet;
    const gain = net > 0 ? `+${formatTokens(net)}` : formatTokens(net);
    let outcome = 'even, bet back';
    if (seat.result === 'win')
      outcome = `win ${gain} tokens`;
    else if (seat.result === 'loss')
      outcome = `loss ${gain} tokens`;
    let how = '';
    if (seat.busted)
      how = ' bust';
    else if (seat.blackjack)
      how = ' blackjack';
    lines.push(`${seatName(view, seat.seat)}: ${handText(seat.cards, seat.value)}${how}, ${outcome}.`);
  }
  return lines;
}

/** Blackjack at a table: the table plumbing of `TableGame` and the player's moves. */
export class BlackjackTableGame extends TableGame {
  private readonly blackjackApi: BlackjackTableApi;

  constructor(deps: Omit<TableGameDeps, 'api' | 'kind'> & { api: BlackjackTableApi }) {
    super({ ...deps, kind: 'blackjack' });
    this.blackjackApi = deps.api;
  }

  async act(action: BlackjackAction): Promise<void> {
    const { view } = this.state;
    const options = view?.blackjackHand?.options;
    if (!view || !options || view.turnSeat !== view.mySeat || !options.includes(action))
      return;
    await this.callTable(async () => this.blackjackApi.blackjackTableAct(action));
  }
}
