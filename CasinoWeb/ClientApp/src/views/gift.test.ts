import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import type { GiftResult, Member } from '@/protocol';

import { CallRefusedError } from '@/casinoApi';
import { parseAmount, renderGiftScreen, SEARCH_DELAY_MS } from '@/views/gift';

const bob: Member = { id: '987654321098765432', name: 'Bob' };
const bobby: Member = { id: '2', name: 'Bobby' };

function setup(overrides: { giftTokens?: (id: string, amount: number) => Promise<GiftResult>; membersSearch?: (text: string) => Promise<Member[]> } = {}) {
  const membersSearch = vi.fn(overrides.membersSearch ?? (async () => Promise.resolve([bob, bobby])));
  const giftTokens = vi.fn(overrides.giftTokens ?? (async () => Promise.resolve({ balance: 900, recipientName: 'Bob', status: 'ok' } satisfies GiftResult)));
  const handlers = { onBack: vi.fn(), onBalance: vi.fn(), onSent: vi.fn() };
  const screen = renderGiftScreen({ api: { giftTokens, membersSearch }, ...handlers });
  document.body.append(screen.element);
  const q = <T extends HTMLElement>(selector: string): T => screen.element.querySelector<T>(selector)!;
  return {
    ...handlers,
    amount: q<HTMLInputElement>('[data-testid=amount]'),
    giftTokens,
    members: () => [...screen.element.querySelectorAll<HTMLButtonElement>('.members button')],
    membersSearch,
    message: q<HTMLElement>('[data-testid=message]'),
    recipient: q<HTMLInputElement>('[data-testid=recipient]'),
    screen,
    searchMessage: q<HTMLElement>('[data-testid=search-message]'),
    send: q<HTMLButtonElement>('[data-testid=send]'),
    submit: () => q<HTMLFormElement>('form').requestSubmit(),
    type(input: HTMLInputElement, value: string) {
      input.value = value;
      input.dispatchEvent(new Event('input'));
    },
  };
}

/** Searches for "bob", picks the first member and types an amount. */
async function ready(t: ReturnType<typeof setup>, amount = '100'): Promise<void> {
  t.type(t.recipient, 'bob');
  await vi.advanceTimersByTimeAsync(SEARCH_DELAY_MS);
  t.members()[0]!.click();
  t.type(t.amount, amount);
}

describe('parseAmount', () => {
  it('accepts a whole number of tokens above zero and nothing else', () => {
    expect(parseAmount('25')).toBe(25);
    expect(parseAmount(' 7 ')).toBe(7);
    for (const bad of ['', '0', '-5', '+5', '1.5', '1,000', 'abc', '99999999999999999999'])
      expect(parseAmount(bad)).toBeNull();
  });
});

describe('gift screen', () => {
  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    vi.useRealTimers();
    document.body.replaceChildren();
  });

  it('searches 250 ms after the typing stops, once, for the text typed', async () => {
    const t = setup();

    t.type(t.recipient, 'bo');
    await vi.advanceTimersByTimeAsync(SEARCH_DELAY_MS - 1);
    t.type(t.recipient, 'bob');
    await vi.advanceTimersByTimeAsync(SEARCH_DELAY_MS - 1);
    expect(t.membersSearch).not.toHaveBeenCalled();
    await vi.advanceTimersByTimeAsync(1);

    expect(t.membersSearch).toHaveBeenCalledTimes(1);
    expect(t.membersSearch).toHaveBeenCalledWith('bob');
    expect(t.members().map(b => b.textContent)).toEqual(['Bob', 'Bobby']);
  });

  it('does not search for fewer than two characters and says so', async () => {
    const t = setup();

    t.type(t.recipient, 'b');
    await vi.advanceTimersByTimeAsync(1000);

    expect(t.membersSearch).not.toHaveBeenCalled();
    expect(t.searchMessage.textContent).toBe('Type at least 2 characters.');
  });

  it('says so when nobody matches', async () => {
    const t = setup({ membersSearch: async () => Promise.resolve([]) });

    t.type(t.recipient, 'zzz');
    await vi.advanceTimersByTimeAsync(SEARCH_DELAY_MS);

    expect(t.searchMessage.textContent).toBe('No member found.');
  });

  it('keeps the answer of the latest text when an earlier answer arrives later', async () => {
    const answers: ((members: Member[]) => void)[] = [];
    const t = setup({ membersSearch: async () => new Promise<Member[]>(resolve => answers.push(resolve)) });

    t.type(t.recipient, 'bo');
    await vi.advanceTimersByTimeAsync(SEARCH_DELAY_MS);
    t.type(t.recipient, 'bob');
    await vi.advanceTimersByTimeAsync(SEARCH_DELAY_MS);
    answers[1]!([bob]);
    await vi.advanceTimersByTimeAsync(0);
    answers[0]!([bobby]);
    await vi.advanceTimersByTimeAsync(0);

    expect(t.members().map(b => b.textContent)).toEqual(['Bob']);
  });

  it('allows Send only with a picked member and a valid amount', async () => {
    const t = setup();
    t.type(t.recipient, 'bob');
    await vi.advanceTimersByTimeAsync(SEARCH_DELAY_MS);

    t.type(t.amount, '10');
    expect(t.send.disabled).toBe(true);
    t.members()[0]!.click();
    expect(t.send.disabled).toBe(false);
    t.type(t.amount, '0');
    expect(t.send.disabled).toBe(true);
    t.type(t.amount, '10');
    t.type(t.recipient, 'bobb');
    expect(t.send.disabled).toBe(true);
  });

  it('sends the picked member\'s id as text and the amount, then reports the balance and the gift', async () => {
    const t = setup();
    await ready(t);

    t.submit();
    await vi.advanceTimersByTimeAsync(0);

    expect(t.giftTokens).toHaveBeenCalledWith('987654321098765432', 100);
    expect(t.onBalance).toHaveBeenCalledWith(900);
    expect(t.onSent).toHaveBeenCalledWith('You gifted 100 tokens to Bob.');
  });

  it('reports the gift without touching the balance when the server could not read it', async () => {
    const t = setup({ giftTokens: async () => Promise.resolve({ balance: null, recipientName: 'Bob', status: 'ok' }) });
    await ready(t);

    t.submit();
    await vi.advanceTimersByTimeAsync(0);

    expect(t.onBalance).not.toHaveBeenCalled();
    expect(t.onSent).toHaveBeenCalledWith('You gifted 100 tokens to Bob.');
  });

  it.each([
    ['insufficientTokens', 'Insufficient tokens for this gift.'],
    ['self', 'You cannot gift tokens to yourself.'],
    ['invalidAmount', 'Enter a whole number of tokens greater than 0.'],
    ['unknownRecipient', 'That member cannot receive gifts. Search again and pick one from the list.'],
    ['failed', 'The gift failed and nothing was sent. Try again.'],
  ] as const)('shows the %s refusal and stays on the form', async (status, text) => {
    const t = setup({ giftTokens: async () => Promise.resolve({ balance: null, recipientName: '', status }) });
    await ready(t, '5000');

    t.submit();
    await vi.advanceTimersByTimeAsync(0);

    expect(t.message.textContent).toBe(text);
    expect(t.message.dataset.error).toBe('true');
    expect(t.onSent).not.toHaveBeenCalled();
    expect(t.onBalance).not.toHaveBeenCalled();
    expect(t.send.disabled).toBe(false);
  });

  it('says why a refused call was refused, and a lost connection in its own words', async () => {
    const refusals = [new CallRefusedError('slow-down'), new Error('offline')];
    const t = setup({ giftTokens: async () => Promise.reject(refusals.shift()) });
    await ready(t, '5');

    t.submit();
    await vi.advanceTimersByTimeAsync(0);
    expect(t.message.textContent).toBe('Slow down: try again in a moment.');

    t.submit();
    await vi.advanceTimersByTimeAsync(0);
    expect(t.message.textContent).toBe('The gift could not be sent. Check your connection and try again.');
  });

  it('sends nothing twice while a gift is on its way', async () => {
    const t = setup({ giftTokens: async () => new Promise<GiftResult>(() => {}) });
    await ready(t, '5');

    t.submit();
    t.submit();

    expect(t.giftTokens).toHaveBeenCalledTimes(1);
    expect(t.send.disabled).toBe(true);
  });

  it('goes back to the lobby', () => {
    const t = setup();

    t.screen.element.querySelector<HTMLButtonElement>('.game-bar button')!.click();

    expect(t.onBack).toHaveBeenCalled();
  });
});
