import type { BlackjackTableApi } from '@/games/blackjackTable/blackjackTableGame';
import type { TableStage, TableViewState } from '@/games/tables/tableGame';
import type { BlackjackAction, TableView } from '@/protocol';

import { h } from '@/dom';
import { BlackjackTableGame, handText, resultLines } from '@/games/blackjackTable/blackjackTableGame';
import { cardLabel } from '@/games/cards/cardText';
import { formatTokens } from '@/games/slots/slotsGame';
import { seatName, secondsLeft, TURN_SECONDS, whoseTurn } from '@/games/tables/tableGame';
import { renderTables, stakesLabel } from '@/views/tables';

export interface BlackjackTableScreen {
  element: HTMLElement;
  destroy: () => void;
}

export interface BlackjackTableScreenDeps {
  api: BlackjackTableApi;
  /** Called with whether the member is at a table, seated or watching, or on the way to one: the screen must then stay open. */
  onAtTable?: (atTable: boolean) => void;
  onBack: () => void;
  onBalance: (balance: number) => void;
  /** Starts the table drawing. Replaceable in tests, where there is no canvas. */
  mountStage?: (container: HTMLElement) => Promise<{ destroy: () => void; stage: TableStage }>;
  /** Milliseconds, as `Date.now`; replaceable in tests. */
  now?: () => number;
}

/** Imported here, not at the top, so the login and closed pages (and the tests) never load Phaser; the room has already loaded it when a table opens. */
async function mountPhaserStage(container: HTMLElement): Promise<{ destroy: () => void; stage: TableStage }> {
  const [{ default: Phaser }, { BlackjackTableScene }, { STAGE }] = await Promise.all([import('phaser'), import('@/games/blackjackTable/blackjackTableScene'), import('@/games/poker/layout')]);
  return new Promise((resolve) => {
    let game: { destroy: (removeCanvas: boolean) => void } | undefined;
    const scene = new BlackjackTableScene(stage => resolve({ destroy: () => game?.destroy(true), stage }));
    game = new Phaser.Game({
      audio: { noAudio: true },
      backgroundColor: getComputedStyle(document.documentElement).getPropertyValue('--color-surface').trim(),
      height: STAGE.height,
      parent: container,
      // The box is hidden, so 0 px high, when the game starts: Phaser would then style it itself and cut the canvas's frame.
      scale: { autoCenter: Phaser.Scale.CENTER_HORIZONTALLY, expandParent: false, mode: Phaser.Scale.FIT },
      scene,
      type: Phaser.AUTO,
      width: STAGE.width,
    });
  });
}

function renderRules(): HTMLElement {
  return h(
    'details',
    { class: 'paytable' },
    h('summary', {}, 'Rules'),
    h('p', {}, 'Blackjack against the dealer for up to 6 players at one table. Get closer to 21 than the dealer without going over. Number cards count their value, faces 10, an ace 11 or 1. Every player and the dealer get two cards; one of the dealer\'s stays face down until all players have finished.'),
    h(
      'ul',
      {},
      h('li', {}, 'Bet: a table has one bet per hand (10, 50 or 250). It leaves your balance when the cards are dealt, and you need one bet to sit and to be dealt in.'),
      h('li', {}, 'Seats: 6 per table, and one seat per member across all tables. A hand is dealt 5 seconds after the previous one as soon as a seated player can cover the bet.'),
      h('li', {}, 'Turn order: players act one after another in seat order, once each round. Hit: take another card. Stand: keep your hand.'),
      h('li', {}, 'Double down: bet as much again, take exactly one more card, then stand. It needs a balance that covers the second bet; otherwise it is refused and you choose again.'),
      h('li', {}, 'The dealer plays after the last player, draws below 17 and also hits on a soft 17 (17 counting an ace as 11), then stands.'),
      h('li', {}, 'A win pays 2× your bet (your bet back plus the same again), a tie gives your bet back, a bust or a loss keeps it. A natural (an ace and a ten-value card as your first two cards) pays 1:1 like any win, and wins even when the dealer has one too.'),
      h('li', {}, 'You have 30 seconds per move. On a timeout you stand. After two missed moves in a row you stand up when the hand ends.'),
      h('li', {}, 'Leaving the table during a hand stands your hand, and it is settled as usual. If you lose your connection, your seat is kept for 60 seconds and your moves still time out meanwhile.'),
    ),
  );
}

function seatFlags(view: TableView, seat: number): string[] {
  const flags: string[] = [];
  const taken = view.seats.find(s => s.seat === seat);
  const inHand = view.blackjackHand?.seats.find(s => s.seat === seat);
  if (view.turnSeat === seat)
    flags.push('to act');
  if (inHand?.busted)
    flags.push('bust');
  else if (inHand?.blackjack)
    flags.push('blackjack');
  else if (inHand?.stood && inHand.result === null)
    flags.push('stands');
  if (taken?.isAi)
    flags.push('AI');
  if (taken?.away)
    flags.push('away');
  return flags;
}

/** The dealer's cards in words; while the hand runs the second card is face down. */
function dealerText(view: TableView): string {
  const hand = view.blackjackHand;
  if (!hand)
    return '';
  if (hand.finished)
    return `Dealer: ${handText(hand.dealer, hand.dealerValue)}${hand.dealerValue > 21 ? ' bust' : ''}`;
  return `Dealer: ${hand.dealer.map(cardLabel).join(' ')} and one card face down (${hand.dealerValue} + ?)`;
}

/**
 * The blackjack tables page: the open tables and, once seated or watching, the table (a Phaser canvas) with the moves
 * around it as ordinary form controls, which keep the keyboard and screen readers working, and the seats, cards and result
 * repeated in words. The controller owns the behavior; this only shows its state. The page shares the poker page's layout
 * and styles (`.poker-*`).
 */
export function renderBlackjackTableScreen(deps: BlackjackTableScreenDeps): BlackjackTableScreen {
  const mountStage = deps.mountStage ?? mountPhaserStage;
  const now = deps.now ?? Date.now;
  let destroyed = false;
  let destroyStage: () => void = () => {};

  const stageBox = h('div', { class: 'poker-stage' });
  // The canvas starts with the first table to draw. The controls work before it is up; what they ask it to draw waits for it.
  let mounted: Promise<TableStage> | undefined;
  async function table(): Promise<TableStage> {
    mounted ??= mountStage(stageBox).then((result) => {
      if (destroyed)
        result.destroy();
      else
        destroyStage = result.destroy;
      return result.stage;
    });
    return mounted;
  }
  // A table that fails to load must not hold up the game: everything is also shown in words, so play goes on without it.
  const ignore = (): void => {};
  const stage: TableStage = {
    show: (view) => {
      if (view || mounted)
        void table().then(s => destroyed || s.show(view)).catch(ignore);
    },
  };

  const game = new BlackjackTableGame({ api: deps.api, hooks: { onBalance: deps.onBalance, onChange: state => render(state) }, now, stage });

  const backButton = h('button', { class: 'button secondary', type: 'button' }, '← Lobby');
  backButton.addEventListener('click', deps.onBack);
  const leaveButton = h('button', { 'class': 'button secondary', 'data-testid': 'leave', 'type': 'button' }, 'Leave table');
  leaveButton.addEventListener('click', () => void game.leave());

  const tables = renderTables('blackjack', {
    onCreate: bet => void game.create(bet),
    onSit: id => void game.sit(id),
    onWatch: id => void game.watch(id),
  });

  const loading = h('p', { class: 'message' }, 'Loading…');
  const retryButton = h('button', { class: 'button', type: 'button' }, 'Try again');
  retryButton.addEventListener('click', () => void game.load());
  const message = h('p', { 'class': 'message', 'data-testid': 'message', 'role': 'status' });

  // The table.
  const info = h('p', { 'data-testid': 'info' });
  const turn = h('p', { 'class': 'turn', 'data-testid': 'turn', 'role': 'status' });
  const turnBar = h('progress', { 'aria-hidden': 'true', 'max': String(TURN_SECONDS), 'value': '0' });
  const dealer = h('p', { 'data-testid': 'dealer' });
  const seats = h('ul', { 'class': 'poker-seats', 'data-testid': 'seats' });
  const results = h('ul', { 'class': 'results', 'data-testid': 'results', 'role': 'status' });

  const actionButton = (action: BlackjackAction, label: string): HTMLButtonElement => {
    const button = h('button', { 'class': 'button', 'data-action': action, 'type': 'button' }, label);
    button.addEventListener('click', () => void game.act(action));
    return button;
  };
  const hitButton = actionButton('hit', 'Hit');
  const standButton = actionButton('stand', 'Stand');
  const doubleButton = actionButton('doubleDown', 'Double down');
  const controls = h('div', { class: 'poker-controls' }, h('div', { class: 'spin-row' }, hitButton, standButton, doubleButton));

  const addAiButton = h('button', { 'class': 'button secondary small', 'data-testid': 'add-ai', 'type': 'button' }, 'Add AI seat');
  addAiButton.addEventListener('click', () => void game.addAi());
  const removeAiButton = h('button', { 'class': 'button secondary small', 'data-testid': 'remove-ai', 'type': 'button' }, 'Remove AI seat');
  removeAiButton.addEventListener('click', () => void game.removeAi());
  const aiRow = h('div', { class: 'presets' }, addAiButton, removeAiButton);

  controls.hidden = true;
  aiRow.hidden = true;

  const tableSection = h('section', { class: 'poker-table' }, info, stageBox, turn, turnBar, dealer, seats, controls, aiRow, results);

  const element = h(
    'main',
    { class: 'game-screen poker-screen' },
    h('div', { class: 'game-bar' }, backButton, leaveButton, h('h1', {}, 'Blackjack tables')),
    loading,
    retryButton,
    tables.element,
    tableSection,
    message,
    h('div', {}, renderRules()),
  );

  function renderControls(state: Readonly<TableViewState>, view: TableView): void {
    const options = view.blackjackHand?.options;
    controls.hidden = options === null || options === undefined || view.turnSeat !== view.mySeat;
    if (controls.hidden || !options)
      return;
    const bet = view.blackjackHand?.seats.find(s => s.seat === view.mySeat)?.bet ?? view.stakes.bigBlind;
    for (const [button, action] of [[hitButton, 'hit'], [standButton, 'stand'], [doubleButton, 'doubleDown']] as const) {
      button.hidden = !options.includes(action);
      button.disabled = state.busy;
    }
    doubleButton.textContent = `Double down (+${formatTokens(bet)})`;
  }

  function renderSeats(view: TableView): void {
    const items: HTMLElement[] = [];
    for (let seat = 0; seat < view.maxSeats; seat++) {
      const taken = view.seats.find(s => s.seat === seat);
      const inHand = view.blackjackHand?.seats.find(s => s.seat === seat);
      if (!taken) {
        const item = h('li', { 'data-seat': String(seat) }, h('strong', {}, `Seat ${seat + 1}: `), 'empty');
        if (view.mySeat === null) {
          const sit = h('button', { 'class': 'button small', 'data-action': 'sit-seat', 'type': 'button' }, 'Sit here');
          sit.disabled = game.state.busy;
          sit.addEventListener('click', () => void game.sit(view.id, seat));
          item.append(' ', sit);
        }
        items.push(item);
        continue;
      }
      const parts = [seat === view.mySeat ? `${taken.name} (you)` : taken.name];
      const flags = seatFlags(view, seat);
      if (flags.length > 0)
        parts.push(flags.join(', '));
      if (inHand) {
        parts.push(`bet ${formatTokens(inHand.bet)}`);
        parts.push(`cards ${handText(inHand.cards, inHand.value)}`);
      }
      items.push(h('li', { 'data-seat': String(seat) }, h('strong', {}, `Seat ${seat + 1}: `), parts.join(' · ')));
    }
    seats.replaceChildren(...items);
  }

  function renderTable(state: Readonly<TableViewState>, view: TableView): void {
    info.textContent = `Table ${view.id} · ${stakesLabel('blackjack', view.stakes)}${view.mySeat === null ? ' · you are watching' : ''}`;
    dealer.textContent = dealerText(view);
    renderSeats(view);
    renderControls(state, view);
    results.replaceChildren(...resultLines(view).map(line => h('li', {}, line)));
    const watcher = view.mySeat === null;
    leaveButton.textContent = watcher ? 'Stop watching' : 'Leave table';
    aiRow.hidden = !state.allowAiSeats || watcher;
    addAiButton.disabled = state.busy;
    removeAiButton.disabled = state.busy;
    updateClock();
  }

  /** The countdown text and bar, refreshed every moment without rebuilding the table. */
  function updateClock(): void {
    const { nextHandEndsAt, turnEndsAt, view } = game.state;
    if (!view) {
      turn.textContent = '';
      turnBar.hidden = true;
      return;
    }
    const whose = whoseTurn(view);
    const turnSeconds = secondsLeft(turnEndsAt, now());
    const nextSeconds = secondsLeft(nextHandEndsAt, now());
    turnBar.hidden = !(whose && turnSeconds !== null);
    if (whose && turnSeconds !== null) {
      turn.textContent = whose.mine ? `Your turn: ${turnSeconds} s left` : `Waiting for ${seatName(view, whose.seat)}: ${turnSeconds} s left`;
      turnBar.value = turnSeconds;
    }
    else if (nextSeconds !== null) {
      turn.textContent = `Next hand in ${nextSeconds} s`;
    }
    else if (view.handRunning) {
      turn.textContent = 'Hand in progress';
    }
    else {
      turn.textContent = `Waiting for players: at least one seated player with ${formatTokens(view.stakes.minBalance)} tokens.`;
    }
  }

  function render(state: Readonly<TableViewState>): void {
    const { phase, view } = state;
    const atTable = phase === 'table' && view !== null;
    loading.hidden = phase !== 'loading' || state.message !== '';
    retryButton.hidden = phase !== 'loading' || state.message === '';
    tables.element.hidden = phase !== 'list';
    tableSection.hidden = !atTable;
    backButton.hidden = atTable;
    deps.onAtTable?.(atTable || (phase === 'list' && state.busy));
    leaveButton.hidden = !atTable;
    leaveButton.disabled = state.busy;
    message.textContent = phase === 'closed' ? 'The casino is closed right now. Come back later.' : state.message;
    message.dataset.error = String(state.messageIsError);
    if (phase === 'list')
      tables.update(state.tables, state.stakes, state.busy);
    if (atTable)
      renderTable(state, view);
  }

  const clock = setInterval(updateClock, 250);
  render(game.state);
  void game.load();

  return {
    destroy() {
      destroyed = true;
      clearInterval(clock);
      game.destroy();
      destroyStage();
    },
    element,
  };
}
