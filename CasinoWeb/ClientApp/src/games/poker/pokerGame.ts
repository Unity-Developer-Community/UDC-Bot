import type { TableApi, TableGameDeps } from '@/games/tables/tableGame';
import type { PokerActionKind, TableCall, TableView } from '@/protocol';

import { cardLabel } from '@/games/cards/cardText';
import { formatTokens } from '@/games/slots/slotsGame';
import { seatName, TableGame } from '@/games/tables/tableGame';

/** The hub calls and pushes the poker controller uses; `CasinoApi` provides them. */
export interface PokerApi extends TableApi {
  pokerAct: (action: PokerActionKind, amount: number) => Promise<TableCall>;
}

/** The result of a finished hand in words, so nothing rests on the drawing alone. Empty while the hand runs. */
export function resultLines(view: TableView): string[] {
  const result = view.hand?.result;
  if (!result)
    return [];
  const lines: string[] = [];
  const shown = (seat: number): string | undefined => result.shown.find(s => s.seat === seat)?.description;
  for (const { amount, seat } of result.winnings.filter(w => w.amount > 0)) {
    const how = shown(seat);
    const subject = seat === view.mySeat ? 'You win' : `${seatName(view, seat)} wins`;
    let reason = '';
    if (how !== undefined)
      reason = ` with ${how}`;
    else if (!result.showdown)
      reason = ' (everyone else folded)';
    lines.push(`${subject} ${formatTokens(amount)} tokens${reason}.`);
  }
  for (const hand of result.shown) {
    if (!result.winnings.some(w => w.seat === hand.seat && w.amount > 0))
      lines.push(`${seatName(view, hand.seat)}: ${hand.holeCards.map(cardLabel).join(' ')} (${hand.description}).`);
  }
  const mine = view.hand?.seats.find(s => s.seat === view.mySeat);
  if (mine) {
    const net = (result.winnings.find(w => w.seat === mine.seat)?.amount ?? 0) - mine.committed;
    if (net > 0)
      lines.push(`Your result: +${formatTokens(net)} tokens.`);
    else if (net < 0)
      lines.push(`Your result: ${formatTokens(net)} tokens.`);
    else
      lines.push('Your result: even.');
  }
  return lines;
}

/** Poker at a table: the table plumbing of `TableGame` and the poker moves. */
export class PokerGame extends TableGame {
  private readonly pokerApi: PokerApi;

  constructor(deps: Omit<TableGameDeps, 'api' | 'kind'> & { api: PokerApi }) {
    super({ ...deps, kind: 'poker' });
    this.pokerApi = deps.api;
  }

  async act(kind: PokerActionKind, amount = 0): Promise<void> {
    const { view } = this.state;
    const options = view?.hand?.options;
    if (!view || !options || view.turnSeat !== view.mySeat || !options.actions.includes(kind))
      return;
    let total = 0;
    if (kind === 'allIn')
      total = options.allInTo;
    else if (kind === 'bet' || kind === 'raise')
      total = Math.min(Math.max(Math.round(amount), options.minRaiseTo), options.maxRaiseTo);
    await this.callTable(async () => this.pokerApi.pokerAct(kind, total));
  }
}
