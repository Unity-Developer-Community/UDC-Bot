import Phaser from 'phaser';

import type { TableStage } from '@/games/tables/tableGame';
import type { BlackjackTableSeat, Card, TableSeat, TableView } from '@/protocol';

import { colorNumber, drawCard, themeToken } from '@/games/cards/cardDrawing';
import { CENTER, seatPosition } from '@/games/poker/layout';
import { formatTokens } from '@/games/slots/slotsGame';

const DEALER_CARD = { height: 62, width: 44 };
const DEALER_STEP = 34;
const SEAT_CARD = { height: 50, width: 36 };
const SEAT_BOX = { height: 118, width: 140 };
const FONT = 'system-ui, sans-serif';

/**
 * The blackjack table: the seats around an oval as at the poker table, the dealer's cards in the middle. It draws the
 * view it is given and decides nothing; every change of the view redraws the whole table. Whose turn it is shows as a
 * thicker seat outline and the words TO ACT, never by color alone. The dealer's face-down card is drawn as a card back:
 * the server never sends it before the dealer plays.
 */
export class BlackjackTableScene extends Phaser.Scene implements TableStage {
  private layer!: Phaser.GameObjects.Container;
  private readonly onReady: (stage: TableStage) => void;

  constructor(onReady: (stage: TableStage) => void) {
    super('blackjackTable');
    this.onReady = onReady;
  }

  create(): void {
    const table = this.add.ellipse(CENTER.x, CENTER.y, 470, 270, colorNumber(themeToken('--color-bg')));
    table.setStrokeStyle(3, colorNumber(themeToken('--color-border')));
    this.layer = this.add.container(0, 0);
    this.onReady(this);
  }

  show(view: TableView | null): void {
    this.layer.removeAll(true);
    if (!view)
      return;
    for (let seat = 0; seat < view.maxSeats; seat++)
      this.drawSeat(view, seat);
    this.drawDealer(view);
  }

  private text(x: number, y: number, content: string, size: number, bold = false, color = themeToken('--color-text')): Phaser.GameObjects.Text {
    const text = this.add.text(x, y, content, { color, fontFamily: FONT, fontSize: `${size}px`, fontStyle: bold ? 'bold' : 'normal' }).setOrigin(0.5);
    this.layer.add(text);
    return text;
  }

  private card(x: number, y: number, card: Card | null, size: { height: number; width: number }, alpha = 1): void {
    const container = this.add.container(x, y);
    container.add(drawCard(this, card, size));
    container.setAlpha(alpha);
    this.layer.add(container);
  }

  private drawDealer(view: TableView): void {
    const hand = view.blackjackHand;
    if (!hand) {
      this.text(CENTER.x, CENTER.y, view.nextHandSecondsLeft === null ? 'Waiting for players' : 'Next hand soon', 18, true);
      return;
    }
    this.text(CENTER.x, CENTER.y - 62, 'DEALER', 13, true, themeToken('--color-muted'));
    // While the hand runs the server sends only the first card; the second lies face down.
    const shown: (Card | null)[] = hand.finished || hand.dealer.length !== 1 ? hand.dealer : [...hand.dealer, null];
    const start = CENTER.x - ((shown.length - 1) * DEALER_STEP) / 2;
    shown.forEach((card, index) => this.card(start + index * DEALER_STEP, CENTER.y - 12, card, DEALER_CARD));
    this.text(CENTER.x, CENTER.y + 36, hand.finished ? `${hand.dealerValue}${hand.dealerValue > 21 ? ' BUST' : ''}` : `${hand.dealerValue} + ?`, 15, true);
  }

  private drawSeat(view: TableView, seat: number): void {
    const at = seatPosition(seat, view.mySeat, view.maxSeats);
    const taken = view.seats.find(s => s.seat === seat);
    const border = colorNumber(themeToken('--color-border'));
    if (!taken) {
      const box = this.add.rectangle(at.x, at.y, SEAT_BOX.width, 44).setStrokeStyle(1, border);
      this.layer.add(box);
      this.text(at.x, at.y, `Seat ${seat + 1}: empty`, 13, false, themeToken('--color-muted'));
      return;
    }

    const inHand = view.blackjackHand?.seats.find(s => s.seat === seat);
    const toAct = view.turnSeat === seat;
    const box = this.add.rectangle(at.x, at.y, SEAT_BOX.width, SEAT_BOX.height, colorNumber(themeToken('--color-surface')));
    box.setStrokeStyle(toAct ? 5 : 1, toAct ? colorNumber(themeToken('--color-accent')) : border);
    this.layer.add(box);
    const name = `${taken.name.length > 14 ? `${taken.name.slice(0, 13)}…` : taken.name}${seat === view.mySeat ? ' (you)' : ''}`;
    this.text(at.x, at.y - 48, name, 13, true);
    if (inHand) {
      this.drawCards(inHand, at.x, at.y - 12);
      this.text(at.x, at.y + 29, this.statusLine(view, taken, inHand), 12, toAct, themeToken('--color-muted'));
      this.text(at.x, at.y + 46, `Bet ${formatTokens(inHand.bet)}`, 13, true);
    }
    else {
      this.text(at.x, at.y + 6, this.statusLine(view, taken, undefined), 12, false, themeToken('--color-muted'));
    }
  }

  /** The seat's cards in a row that overlaps once they would not fit in the seat box. */
  private drawCards(inHand: BlackjackTableSeat, x: number, y: number): void {
    const count = inHand.cards.length;
    const step = count > 1 ? Math.min(SEAT_CARD.width - 4, (SEAT_BOX.width - 20 - SEAT_CARD.width) / (count - 1)) : 0;
    const start = x - (step * (count - 1)) / 2;
    inHand.cards.forEach((card, index) => this.card(start + index * step, y, card, SEAT_CARD));
  }

  /** The seat's state in words: who acts, its value, bust, blackjack, the result. */
  private statusLine(view: TableView, taken: TableSeat, inHand: BlackjackTableSeat | undefined): string {
    const parts: string[] = [];
    if (view.turnSeat === taken.seat)
      parts.push('TO ACT');
    if (inHand) {
      parts.push(String(inHand.value));
      if (inHand.busted)
        parts.push('BUST');
      else if (inHand.blackjack)
        parts.push('BLACKJACK');
      else if (inHand.stood && inHand.result === null)
        parts.push('stands');
      if (inHand.result === 'win')
        parts.push(`won ${formatTokens(inHand.credited - inHand.bet)}`);
      else if (inHand.result === 'tie')
        parts.push('push');
      else if (inHand.result === 'loss')
        parts.push('lost');
    }
    else if (view.handRunning) {
      parts.push('next hand');
    }
    if (taken.isAi)
      parts.push('AI');
    if (taken.away)
      parts.push('away');
    return parts.join(' · ');
  }
}
