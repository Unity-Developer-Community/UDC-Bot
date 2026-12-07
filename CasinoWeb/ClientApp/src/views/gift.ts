import type { GiftResult, GiftStatus, Member } from '@/protocol';

import { h } from '@/dom';
import { formatTokens } from '@/games/slots/slotsGame';
import { refusalMessage } from '@/views/refusal';

/** How long the typing must stop before the search runs. */
export const SEARCH_DELAY_MS = 250;
/** The server finds nobody for a text outside these lengths. */
export const MIN_SEARCH_LENGTH = 2;
export const MAX_SEARCH_LENGTH = 32;

export interface GiftApi {
  giftTokens: (recipientId: string, amount: number) => Promise<GiftResult>;
  membersSearch: (text: string) => Promise<Member[]>;
}

export interface GiftScreenDeps {
  api: GiftApi;
  onBack: () => void;
  /** The sender's balance after a gift. */
  onBalance: (balance: number) => void;
  /** Called after a gift with the sentence to show; the page goes back to the lobby. */
  onSent: (message: string) => void;
}

export interface GiftScreen {
  element: HTMLElement;
  destroy: () => void;
}

const REFUSALS: Record<Exclude<GiftStatus, 'ok'>, string> = {
  failed: 'The gift failed and nothing was sent. Try again.',
  insufficientTokens: 'Insufficient tokens for this gift.',
  invalidAmount: 'Enter a whole number of tokens greater than 0.',
  self: 'You cannot gift tokens to yourself.',
  unknownRecipient: 'That member cannot receive gifts. Search again and pick one from the list.',
};

/** A whole number of tokens above 0 as typed; anything else (a sign, a decimal, a separator) is not an amount. */
export function parseAmount(text: string): number | null {
  const trimmed = text.trim();
  if (!/^\d+$/.test(trimmed))
    return null;
  const amount = Number(trimmed);
  return Number.isSafeInteger(amount) && amount > 0 ? amount : null;
}

/**
 * The gift form: a recipient search that runs when the typing stops, the amount and Send. Only a member the search listed
 * can be picked, and the server checks that again.
 */
export function renderGiftScreen(deps: GiftScreenDeps): GiftScreen {
  let destroyed = false;
  let busy = false;
  let selected: Member | null = null;
  let searchTimer: ReturnType<typeof setTimeout> | undefined;
  // A slow answer to an earlier text must not replace the list of a later one.
  let searchSerial = 0;

  const backButton = h('button', { class: 'button secondary', type: 'button' }, '← Lobby');
  backButton.addEventListener('click', deps.onBack);

  const recipientInput = h('input', {
    'autocomplete': 'off',
    'class': 'bet-input recipient-input',
    'data-testid': 'recipient',
    'id': 'gift-recipient',
    'maxlength': String(MAX_SEARCH_LENGTH),
    'name': 'recipient',
    'type': 'search',
  });
  const results = h('ul', { 'class': 'members', 'aria-label': 'Members found', 'role': 'list' });
  const searchMessage = h('p', { 'class': 'message', 'data-testid': 'search-message', 'role': 'status' });
  const chosen = h('p', { 'class': 'message', 'data-testid': 'chosen' });
  const amountInput = h('input', { 'class': 'bet-input', 'data-testid': 'amount', 'id': 'gift-amount', 'inputmode': 'numeric', 'name': 'amount', 'type': 'text' });
  const sendButton = h('button', { 'class': 'button', 'data-testid': 'send', 'type': 'submit' }, 'Send');
  const message = h('p', { 'class': 'message', 'data-testid': 'message', 'role': 'status' });

  function showMessage(text: string, isError: boolean): void {
    message.textContent = text;
    if (isError)
      message.dataset.error = 'true';
    else
      delete message.dataset.error;
  }

  function refresh(): void {
    sendButton.disabled = busy || selected === null || parseAmount(amountInput.value) === null;
    recipientInput.disabled = busy;
    amountInput.disabled = busy;
    chosen.textContent = selected ? `Sending to ${selected.name}` : '';
  }

  function showResults(members: readonly Member[]): void {
    results.replaceChildren(...members.map((member) => {
      const pick = h('button', { 'class': 'button secondary small', 'data-member': member.id, 'type': 'button' }, member.name);
      pick.addEventListener('click', () => {
        selected = member;
        recipientInput.value = member.name;
        results.replaceChildren();
        searchMessage.textContent = '';
        refresh();
        amountInput.focus();
      });
      return h('li', {}, pick);
    }));
  }

  async function search(text: string): Promise<void> {
    const serial = ++searchSerial;
    try {
      const members = await deps.api.membersSearch(text);
      if (destroyed || serial !== searchSerial)
        return;
      showResults(members);
      searchMessage.textContent = members.length === 0 ? 'No member found.' : '';
      delete searchMessage.dataset.error;
    }
    catch (error) {
      if (destroyed || serial !== searchSerial)
        return;
      showResults([]);
      searchMessage.textContent = refusalMessage(error, 'Could not search the members. Check your connection and try again.');
      searchMessage.dataset.error = 'true';
    }
  }

  recipientInput.addEventListener('input', () => {
    selected = null;
    searchSerial++;
    clearTimeout(searchTimer);
    results.replaceChildren();
    delete searchMessage.dataset.error;
    const text = recipientInput.value.trim();
    if (text.length < MIN_SEARCH_LENGTH) {
      searchMessage.textContent = text.length === 0 ? '' : `Type at least ${MIN_SEARCH_LENGTH} characters.`;
    }
    else {
      searchMessage.textContent = 'Searching…';
      searchTimer = setTimeout(() => void search(text), SEARCH_DELAY_MS);
    }
    refresh();
  });
  amountInput.addEventListener('input', refresh);

  const form = h(
    'form',
    { class: 'gift-form' },
    h('label', { for: 'gift-recipient' }, 'Recipient'),
    recipientInput,
    searchMessage,
    results,
    chosen,
    h('label', { for: 'gift-amount' }, 'Amount (tokens)'),
    amountInput,
    h('div', { class: 'spin-row' }, sendButton),
  );
  form.addEventListener('submit', (event) => {
    event.preventDefault();
    const amount = parseAmount(amountInput.value);
    if (busy || !selected || amount === null)
      return;
    const recipient = selected;
    busy = true;
    showMessage('', false);
    refresh();
    void deps.api.giftTokens(recipient.id, amount).then((result) => {
      if (destroyed)
        return;
      if (result.status === 'ok') {
        if (result.balance !== null)
          deps.onBalance(result.balance);
        deps.onSent(`You gifted ${formatTokens(amount)} tokens to ${result.recipientName}.`);
        return;
      }
      showMessage(REFUSALS[result.status], true);
    }, (error: unknown) => {
      if (!destroyed)
        showMessage(refusalMessage(error, 'The gift could not be sent. Check your connection and try again.'), true);
    }).finally(() => {
      busy = false;
      if (!destroyed)
        refresh();
    });
  });

  const element = h(
    'main',
    { class: 'game-screen' },
    h('div', { class: 'game-bar' }, backButton, h('h1', {}, 'Gift tokens')),
    h('p', {}, 'Find a member by name, pick them from the list and choose how many tokens to send. A gift cannot be taken back.'),
    form,
    message,
  );
  refresh();

  return {
    element,
    destroy() {
      destroyed = true;
      clearTimeout(searchTimer);
    },
  };
}
