import type { HistoryPage, HistoryRow } from '@/protocol';

import { h } from '@/dom';
import { formatTokens } from '@/games/slots/slotsGame';
import { refusalMessage } from '@/views/refusal';

export interface HistoryApi {
  history: (beforeId: number | null) => Promise<HistoryPage>;
}

export interface HistoryScreenDeps {
  api: HistoryApi;
  onBack: () => void;
  /** How a row's time is shown; replaceable in tests. */
  formatTime?: (iso: string) => string;
}

export interface HistoryScreen {
  element: HTMLElement;
  destroy: () => void;
}

function defaultFormatTime(iso: string): string {
  return new Date(iso).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' });
}

/** `+100 tokens` or `-30 tokens`, as `/casino tokens history` words an amount. */
export function amountText(amount: number): string {
  return `${amount >= 0 ? '+' : '-'}${formatTokens(Math.abs(amount))} tokens`;
}

/**
 * The token history, newest first. It starts with the newest 20 rows; `Show more` adds the next 20 below the last row seen,
 * so rows that arrive meanwhile never repeat or skip one.
 */
export function renderHistoryScreen(deps: HistoryScreenDeps): HistoryScreen {
  const formatTime = deps.formatTime ?? defaultFormatTime;
  let destroyed = false;
  let loading = false;
  let lastId: number | null = null;

  const backButton = h('button', { class: 'button secondary', type: 'button' }, '← Lobby');
  backButton.addEventListener('click', deps.onBack);

  const list = h('ul', { 'class': 'history', 'aria-label': 'Transactions', 'role': 'list' });
  const message = h('p', { 'class': 'message', 'data-testid': 'message', 'role': 'status' }, 'Loading…');
  const moreButton = h('button', { 'class': 'button', 'data-testid': 'more', 'type': 'button' }, 'Show more');
  moreButton.hidden = true;

  function row(entry: HistoryRow): HTMLElement {
    return h(
      'li',
      { 'class': 'history-row', 'data-id': String(entry.id) },
      h('span', { class: 'history-title' }, `${entry.emoji} ${entry.title}`),
      h(
        'span',
        { class: 'history-detail' },
        `${amountText(entry.amount)} · `,
        h('time', { datetime: entry.createdAt }, formatTime(entry.createdAt)),
      ),
      ...(entry.description ? [h('span', { class: 'history-description' }, entry.description)] : []),
    );
  }

  async function load(): Promise<void> {
    if (loading)
      return;
    loading = true;
    moreButton.disabled = true;
    message.textContent = 'Loading…';
    delete message.dataset.error;
    try {
      const page = await deps.api.history(lastId);
      if (destroyed)
        return;
      list.append(...page.rows.map(row));
      lastId = page.rows.at(-1)?.id ?? lastId;
      message.textContent = list.children.length === 0 ? 'No transactions yet.' : '';
      moreButton.textContent = 'Show more';
      moreButton.hidden = !page.hasMore;
    }
    catch (error) {
      if (destroyed)
        return;
      message.textContent = refusalMessage(error, 'Could not load the history. Check your connection and try again.');
      message.dataset.error = 'true';
      moreButton.textContent = 'Try again';
      moreButton.hidden = false;
    }
    finally {
      loading = false;
      moreButton.disabled = false;
    }
  }
  moreButton.addEventListener('click', () => void load());

  const element = h(
    'main',
    { class: 'game-screen' },
    h('div', { class: 'game-bar' }, backButton, h('h1', {}, 'History')),
    list,
    message,
    moreButton,
  );
  void load();

  return {
    element,
    destroy() {
      destroyed = true;
    },
  };
}
