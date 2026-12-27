import type { RpsApi } from '@/games/rps/rpsGame';
import type { TableViewState } from '@/games/tables/tableGame';
import type { RpsChoice, TableView } from '@/protocol';

import { h } from '@/dom';
import { CHOICES, choiceText, resultLines, RpsGame } from '@/games/rps/rpsGame';
import { formatTokens } from '@/games/slots/slotsGame';
import { seatName, secondsLeft, TURN_SECONDS, whoseTurn } from '@/games/tables/tableGame';
import { renderTables, stakesLabel } from '@/views/tables';

export interface RpsScreen {
  element: HTMLElement;
  destroy: () => void;
}

export interface RpsScreenDeps {
  api: RpsApi;
  /** Called with whether the member is at a table, seated or watching, or on the way to one: the screen must then stay open. */
  onAtTable?: (atTable: boolean) => void;
  onBack: () => void;
  onBalance: (balance: number) => void;
  /** Milliseconds, as `Date.now`; replaceable in tests. */
  now?: () => number;
}

function renderRules(): HTMLElement {
  return h(
    'details',
    { class: 'paytable' },
    h('summary', {}, 'Rules'),
    h('p', {}, 'Rock Paper Scissors against another member at a table of two seats. Rock beats scissors, scissors beat paper, paper beats rock. The winner takes both bets.'),
    h(
      'ul',
      {},
      h('li', {}, 'Bet: a table has one bet per hand (10, 50 or 250). It leaves your balance when the hand is dealt, and you need one bet to sit and to be dealt in.'),
      h('li', {}, 'Seats: 2 per table, and one seat per member across all tables. A hand is dealt 5 seconds after the previous one as soon as both players are back and can cover the bet.'),
      h('li', {}, 'Turn order: the players choose one after the other, and the player who chooses first changes every hand. A choice stays hidden from everyone, you included, until both players have chosen.'),
      h('li', {}, 'A win pays both bets, a tie gives each player their bet back.'),
      h('li', {}, 'You have 30 seconds to choose. If your turn runs out you lose the hand. After two missed turns in a row you stand up when the hand ends.'),
      h('li', {}, 'Leaving the table during a hand loses it. If you lose your connection, your seat is kept for 60 seconds and your turn still times out meanwhile.'),
    ),
  );
}

function seatFlags(view: TableView, seat: number): string[] {
  const flags: string[] = [];
  const taken = view.seats.find(s => s.seat === seat);
  const inHand = view.rpsHand?.seats.find(s => s.seat === seat);
  if (view.turnSeat === seat)
    flags.push('to choose');
  else if (inHand?.chosen && !view.rpsHand?.finished)
    flags.push('has chosen');
  if (taken?.isAi)
    flags.push('AI');
  if (taken?.away)
    flags.push('away');
  return flags;
}

/** What one seat's hand shows: its symbol and the same in words, so nothing rests on the symbol alone. */
function handLine(view: TableView, seat: number, myChoice: RpsChoice | null): { symbol: string; text: string } {
  const hand = view.rpsHand;
  const inHand = hand?.seats.find(s => s.seat === seat);
  const name = seatName(view, seat);
  if (!hand || !inHand)
    return { symbol: '', text: '' };
  if (inHand.choice)
    return { symbol: CHOICES.find(c => c.choice === inHand.choice)?.symbol ?? '', text: `${name}: ${inHand.choice}` };
  if (inHand.forfeited)
    return { symbol: '✖', text: `${name}: gave up the hand` };
  if (!inHand.chosen) {
    // A hand that ended before this seat's turn (the seat chosen first gave up) never needed its choice.
    return hand.finished
      ? { symbol: '–', text: `${name}: did not need to choose` }
      : { symbol: '…', text: `${name}: has not chosen yet` };
  }
  // The server never shows a choice before both have chosen, so the viewer's own is the one this screen kept.
  const own = seat === view.mySeat && myChoice ? choiceText(myChoice) : 'chose';
  if (hand.finished)
    return { symbol: '?', text: `${name}: ${own}, not revealed because the hand ended early` };
  return { symbol: '?', text: `${name}: ${own}, hidden until both have chosen` };
}

/**
 * The Rock Paper Scissors page: the open tables and, once seated or watching, the table in words and symbols (no canvas: the
 * game is three buttons and two hands) with the choice as ordinary form controls. The controller owns the behavior; this only
 * shows its state. The page shares the poker page's layout and styles (`.poker-*`).
 */
export function renderRpsScreen(deps: RpsScreenDeps): RpsScreen {
  const now = deps.now ?? Date.now;

  const game = new RpsGame({ api: deps.api, hooks: { onBalance: deps.onBalance, onChange: state => render(state) }, now, stage: { show: () => {} } });

  const backButton = h('button', { class: 'button secondary', type: 'button' }, '← Lobby');
  backButton.addEventListener('click', deps.onBack);
  const leaveButton = h('button', { 'class': 'button secondary', 'data-testid': 'leave', 'type': 'button' }, 'Leave table');
  leaveButton.addEventListener('click', () => void game.leave());

  const tables = renderTables('rockPaperScissors', {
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
  const hands = h('ul', { 'class': 'rps-hands', 'data-testid': 'hands' });
  const seats = h('ul', { 'class': 'poker-seats', 'data-testid': 'seats' });
  const results = h('ul', { 'class': 'results', 'data-testid': 'results', 'role': 'status' });

  const choiceButtons = CHOICES.map(({ choice, label, symbol }) => {
    const button = h('button', { 'class': 'button', 'data-choice': choice, 'type': 'button' }, `${symbol} ${label}`);
    button.addEventListener('click', () => void game.choose(choice));
    return button;
  });
  const controls = h('div', { class: 'poker-controls' }, h('div', { class: 'spin-row' }, ...choiceButtons));

  const addAiButton = h('button', { 'class': 'button secondary small', 'data-testid': 'add-ai', 'type': 'button' }, 'Add AI seat');
  addAiButton.addEventListener('click', () => void game.addAi());
  const removeAiButton = h('button', { 'class': 'button secondary small', 'data-testid': 'remove-ai', 'type': 'button' }, 'Remove AI seat');
  removeAiButton.addEventListener('click', () => void game.removeAi());
  const aiRow = h('div', { class: 'presets' }, addAiButton, removeAiButton);

  controls.hidden = true;
  aiRow.hidden = true;

  const tableSection = h('section', { class: 'poker-table' }, info, turn, turnBar, hands, seats, controls, aiRow, results);

  const element = h(
    'main',
    { class: 'game-screen poker-screen' },
    h('div', { class: 'game-bar' }, backButton, leaveButton, h('h1', {}, 'Rock Paper Scissors')),
    loading,
    retryButton,
    tables.element,
    tableSection,
    message,
    h('div', {}, renderRules()),
  );

  function renderControls(state: Readonly<TableViewState>, view: TableView): void {
    const options = view.rpsHand?.options;
    controls.hidden = options === null || options === undefined || view.turnSeat !== view.mySeat;
    if (controls.hidden || !options)
      return;
    for (const button of choiceButtons) {
      button.hidden = !options.includes(button.dataset.choice as RpsChoice);
      button.disabled = state.busy;
    }
  }

  function renderHands(view: TableView): void {
    hands.replaceChildren(...(view.rpsHand?.seats ?? []).map((inHand) => {
      const line = handLine(view, inHand.seat, game.myChoice);
      return h('li', { 'data-seat': String(inHand.seat) }, h('span', { 'aria-hidden': 'true', 'class': 'rps-symbol' }, line.symbol), line.text);
    }));
  }

  function renderSeats(view: TableView): void {
    const items: HTMLElement[] = [];
    for (let seat = 0; seat < view.maxSeats; seat++) {
      const taken = view.seats.find(s => s.seat === seat);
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
      items.push(h('li', { 'data-seat': String(seat) }, h('strong', {}, `Seat ${seat + 1}: `), parts.join(' · ')));
    }
    seats.replaceChildren(...items);
  }

  function renderTable(state: Readonly<TableViewState>, view: TableView): void {
    info.textContent = `Table ${view.id} · ${stakesLabel('rockPaperScissors', view.stakes)}${view.mySeat === null ? ' · you are watching' : ''}`;
    renderHands(view);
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
      turn.textContent = whose.mine ? `Your turn to choose: ${turnSeconds} s left` : `Waiting for ${seatName(view, whose.seat)} to choose: ${turnSeconds} s left`;
      turnBar.value = turnSeconds;
    }
    else if (nextSeconds !== null) {
      turn.textContent = `Next hand in ${nextSeconds} s`;
    }
    else if (view.handRunning) {
      turn.textContent = 'Hand in progress';
    }
    else if (view.seats.length < view.maxSeats) {
      turn.textContent = `Waiting for a second player. Both players need ${formatTokens(view.stakes.minBalance)} tokens.`;
    }
    else {
      turn.textContent = `Waiting for both players to be back with ${formatTokens(view.stakes.minBalance)} tokens each.`;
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
      clearInterval(clock);
      game.destroy();
    },
    element,
  };
}
