import type { Mock } from 'vitest';

import { afterEach, describe, expect, it, vi } from 'vitest';

import { h } from '@/dom';
import { renderDialog } from '@/views/dialog';

function content(heading = 'Slots'): { destroy: Mock<() => void>; element: HTMLElement } {
  return { destroy: vi.fn<() => void>(), element: h('main', {}, h('h1', {}, heading), h('button', { type: 'button' }, 'Spin')) };
}

function press(key: string, init: KeyboardEventInit = {}): KeyboardEvent {
  const event = new KeyboardEvent('keydown', { bubbles: true, cancelable: true, key, ...init });
  document.body.dispatchEvent(event);
  return event;
}

/** A dialog in a page that holds a button to open it from, as the header does. */
function setup(options: Parameters<typeof renderDialog>[0] = {}) {
  const opener = h('button', { type: 'button' }, 'Lobby');
  const dialog = renderDialog(options);
  document.body.append(opener, dialog.element);
  const frame = dialog.element.querySelector<HTMLElement>('[role=dialog]')!;
  return { dialog, frame, opener, title: dialog.element.querySelector('.dialog-title')! };
}

afterEach(() => {
  vi.restoreAllMocks();
  document.body.replaceChildren();
});

describe('renderDialog', () => {
  it('is a hidden layer until it opens, around a dialog that is not modal', () => {
    const { dialog, frame } = setup();

    expect(dialog.element.hidden).toBe(true);
    expect(dialog.isOpen()).toBe(false);

    dialog.open(content());

    expect(dialog.element.hidden).toBe(false);
    expect(dialog.isOpen()).toBe(true);
    // The header stays usable above it, so it must not tell assistive technology the page behind is inert.
    expect(frame.hasAttribute('aria-modal')).toBe(false);
  });

  it('is named by the first heading of its content, and the bar repeats it for the eyes only', () => {
    const { dialog, frame, title } = setup();
    const slots = content('Slots');
    slots.element.append(h('h1', {}, 'Second'));

    dialog.open(slots);

    const heading = slots.element.querySelector('h1')!;
    expect(heading.id).not.toBe('');
    expect(frame.getAttribute('aria-labelledby')).toBe(heading.id);
    expect(title.textContent).toBe('Slots');
    expect(title.getAttribute('aria-hidden')).toBe('true');
  });

  it('keeps the id a heading already has', () => {
    const { dialog, frame } = setup();
    const lobby = content('Lobby');
    lobby.element.querySelector('h1')!.id = 'lobby-heading';

    dialog.open(lobby);

    expect(frame.getAttribute('aria-labelledby')).toBe('lobby-heading');
  });

  it('has no name and an empty title when its content has no heading', () => {
    const { dialog, frame, title } = setup();

    dialog.open({ destroy: vi.fn(), element: h('div') });

    expect(frame.hasAttribute('aria-labelledby')).toBe(false);
    expect(title.textContent).toBe('');
  });

  it('has a Close button that carries the Esc key label and closes it', () => {
    const { dialog } = setup();
    const closeButton = dialog.element.querySelector<HTMLButtonElement>('.dialog-close')!;
    dialog.open(content());

    expect(closeButton.textContent).toBe('CloseEsc');
    expect(closeButton.querySelector('kbd.key')?.textContent).toBe('Esc');
    closeButton.click();

    expect(dialog.isOpen()).toBe(false);
    expect(dialog.element.hidden).toBe(true);
  });

  it('puts the focus on the frame itself when it opens', () => {
    const { dialog, frame, opener } = setup();
    opener.focus();

    dialog.open(content());

    expect(frame.tabIndex).toBe(-1);
    expect(document.activeElement).toBe(frame);
  });

  it('closes on Escape', () => {
    const { dialog } = setup();
    dialog.open(content());

    press('Escape');

    expect(dialog.isOpen()).toBe(false);
  });

  it('ignores an Escape that was handled, one that ends text composing, and any other key', () => {
    const { dialog } = setup();
    dialog.open(content());
    const handled = (event: Event): void => event.preventDefault();
    document.body.addEventListener('keydown', handled, { once: true });

    press('Escape');
    press('Escape', { isComposing: true });
    press('Enter');

    expect(dialog.isOpen()).toBe(true);
  });

  it('does not close on a click outside the frame, and does not trap the focus', () => {
    const { dialog } = setup();
    dialog.open(content());

    dialog.element.click();
    document.body.click();
    const tab = press('Tab');

    expect(dialog.isOpen()).toBe(true);
    expect(tab.defaultPrevented).toBe(false);
  });

  it('replaces the content on show: the old one is destroyed once, the new one inserted, the name and the focus follow', () => {
    const { dialog, frame, opener, title } = setup();
    const list = content('Lobby');
    const slots = content('Slots');
    dialog.open(list, opener);
    list.element.querySelector('button')!.focus();

    dialog.show(slots);

    expect(list.destroy).toHaveBeenCalledTimes(1);
    expect(slots.destroy).not.toHaveBeenCalled();
    expect(dialog.element.contains(list.element)).toBe(false);
    expect(dialog.element.contains(slots.element)).toBe(true);
    expect(frame.getAttribute('aria-labelledby')).toBe(slots.element.querySelector('h1')!.id);
    expect(title.textContent).toBe('Slots');
    expect(document.activeElement).toBe(frame);
  });

  it('works as show when opened while open, and keeps the first opener', () => {
    const { dialog, opener } = setup();
    const other = h('button', { type: 'button' }, 'Other');
    document.body.append(other);
    const list = content('Lobby');
    const slots = content('Slots');
    dialog.open(list, opener);

    dialog.open(slots, other);
    dialog.close();

    expect(list.destroy).toHaveBeenCalledTimes(1);
    expect(slots.destroy).toHaveBeenCalledTimes(1);
    expect(document.activeElement).toBe(opener);
  });

  it('opens on show when it is closed', () => {
    const { dialog, title } = setup();

    dialog.show(content('Poker'));

    expect(dialog.isOpen()).toBe(true);
    expect(title.textContent).toBe('Poker');
  });

  it('destroys the content exactly once on close and empties itself', () => {
    const { dialog, title } = setup();
    const slots = content();
    dialog.open(slots);

    dialog.close();
    dialog.close();

    expect(slots.destroy).toHaveBeenCalledTimes(1);
    expect(dialog.element.hidden).toBe(true);
    expect(dialog.element.contains(slots.element)).toBe(false);
    expect(title.textContent).toBe('');
  });

  it('gives the focus back to the opener', () => {
    const { dialog, opener } = setup();
    opener.focus();
    dialog.open(content(), opener);

    dialog.close();

    expect(document.activeElement).toBe(opener);
  });

  it('gives the focus to the fallback when it has no opener, or the opener left the page', () => {
    const fallback = h('main', { tabindex: '-1' });
    document.body.append(fallback);
    const { dialog, opener } = setup({ fallbackFocus: () => fallback });

    dialog.open(content());
    dialog.close();
    expect(document.activeElement).toBe(fallback);

    dialog.open(content(), opener);
    opener.remove();
    dialog.close();
    expect(document.activeElement).toBe(fallback);
  });

  it('closes without a place for the focus when neither the opener nor the fallback is in the page', () => {
    const { dialog, opener } = setup({ fallbackFocus: () => h('main', { tabindex: '-1' }) });
    dialog.open(content(), opener);
    opener.remove();

    expect(() => dialog.close()).not.toThrow();
    expect(dialog.isOpen()).toBe(false);
  });

  it('tells its owner it opened and closed, and the room takes the focus after it is told', () => {
    const fallback = h('main', { tabindex: '-1' });
    document.body.append(fallback);
    const events: string[] = [];
    fallback.addEventListener('focus', () => events.push('focus'));
    const { dialog } = setup({ fallbackFocus: () => fallback, onClose: () => events.push('closed'), onOpen: () => events.push('opened') });

    dialog.open(content());
    dialog.close();

    expect(events).toEqual(['opened', 'closed', 'focus']);
  });

  it('does nothing on close when nothing is open', () => {
    const onClose = vi.fn();
    const { dialog } = setup({ onClose });

    dialog.close();

    expect(onClose).not.toHaveBeenCalled();
  });

  it('takes its Escape listener off the window once closed', () => {
    // A closed dialog ignores Escape anyway, so only the listener itself shows a leak.
    const added = vi.spyOn(window, 'addEventListener');
    const removed = vi.spyOn(window, 'removeEventListener');
    const { dialog } = setup();

    dialog.open(content());
    const listener = added.mock.calls.find(([type]) => type === 'keydown')?.[1];
    dialog.close();

    expect(listener).toBeDefined();
    expect(removed).toHaveBeenCalledWith('keydown', listener);
  });

  it('leaves Escape to a search field that holds text, which clears it', () => {
    const { dialog } = setup();
    const search = h('input', { type: 'search' });
    dialog.open({ destroy: () => {}, element: h('main', {}, search) });
    const escape = (): boolean => search.dispatchEvent(new KeyboardEvent('keydown', { bubbles: true, cancelable: true, key: 'Escape' }));

    search.value = 'Ad';
    escape();
    expect(dialog.isOpen()).toBe(true);

    search.value = '';
    escape();
    expect(dialog.isOpen()).toBe(false);
  });

  it('ignores Escape and Close while it is locked, and new content unlocks it', () => {
    const { dialog, frame } = setup();
    const close = frame.querySelector<HTMLButtonElement>('.dialog-close')!;
    dialog.open(content());

    dialog.setLocked(true);
    press('Escape');
    close.click();
    expect(dialog.isOpen()).toBe(true);
    expect(close.disabled).toBe(true);

    dialog.show(content('Lobby'));
    expect(close.disabled).toBe(false);
    press('Escape');
    expect(dialog.isOpen()).toBe(false);
  });

  it('closes even when its content fails to destroy', () => {
    const onClose = vi.fn();
    const { dialog } = setup({ onClose });
    const broken = content();
    broken.destroy.mockImplementation(() => {
      throw new Error('destroy failed');
    });
    dialog.open(broken);

    expect(() => dialog.close()).toThrow('destroy failed');

    expect(dialog.isOpen()).toBe(false);
    expect(dialog.element.hidden).toBe(true);
    expect(onClose).toHaveBeenCalledTimes(1);
    expect(broken.destroy).toHaveBeenCalledTimes(1);
  });
});
