import { h } from '@/dom';

/** What the dialog holds: the shape of every screen of the app. */
export interface DialogContent {
  element: HTMLElement;
  /** Called once, when the content is replaced or the dialog closes. */
  destroy: () => void;
}

export interface DialogOptions {
  /** Takes the focus on close when the element that opened the dialog is no longer in the page. */
  fallbackFocus?: () => HTMLElement | null | undefined;
  /** Called once the dialog is closed and its content destroyed, before the focus moves, so what the dialog covered can take it. */
  onClose?: () => void;
  /** Called once the dialog is open, before the focus moves into it. */
  onOpen?: () => void;
}

export interface Dialog {
  /** The layer over the page, hidden while closed. It is a sibling of what it covers, so that can be made `inert` without it. */
  element: HTMLElement;
  /** Destroys the content, hides the layer and gives the focus back. Does nothing when closed. */
  close: () => void;
  isOpen: () => boolean;
  /** Opens the dialog on `content`; `opener` takes the focus back on close. On an open dialog it works as `show`. */
  open: (content: DialogContent, opener?: HTMLElement) => void;
  /** While locked, the member can leave only through the content itself: `Close` and Escape do nothing. New content unlocks it. */
  setLocked: (locked: boolean) => void;
  /** Replaces the content, destroying the old one; opens the dialog when it is closed. */
  show: (content: DialogContent) => void;
}

let headingCount = 0;

/** The browser clears a search field that holds text on Escape, so that press is not the dialog's. */
function isFilledSearch(target: EventTarget | null): boolean {
  return target instanceof HTMLInputElement && target.type === 'search' && target.value !== '';
}

/**
 * A frame over the page for the lobby list and the screens of games and tools. It is not a `<dialog>` opened with
 * `showModal()`: that would make the header unusable, and the header stays usable above it. So there is no `aria-modal`, no
 * focus trap and no close on a click outside; the focus goes into the frame on open and back to the opener on close.
 */
export function renderDialog(options: DialogOptions = {}): Dialog {
  let content: DialogContent | undefined;
  let opener: HTMLElement | undefined;
  let isOpen = false;

  // The content's own heading is the accessible name; the bar shows a copy of its text, which would be read twice.
  const title = h('p', { 'aria-hidden': 'true', 'class': 'dialog-title' });
  const closeButton = h(
    'button',
    { 'aria-keyshortcuts': 'Escape', 'class': 'button secondary dialog-close', 'type': 'button' },
    'Close',
    h('kbd', { 'aria-hidden': 'true', 'class': 'key' }, 'Esc'),
  );
  const body = h('div', { class: 'dialog-body' });
  const frame = h('div', { class: 'dialog', role: 'dialog', tabindex: '-1' }, h('div', { class: 'dialog-bar' }, title, closeButton), body);
  const element = h('div', { class: 'dialog-layer' }, frame);
  element.hidden = true;

  function linkHeading(): void {
    const heading = content?.element.querySelector('h1');
    title.textContent = heading?.textContent ?? '';
    if (!heading) {
      frame.removeAttribute('aria-labelledby');
      return;
    }
    if (!heading.id)
      heading.id = `dialog-heading-${++headingCount}`;
    frame.setAttribute('aria-labelledby', heading.id);
  }

  function put(next: DialogContent): void {
    const previous = content;
    content = next;
    closeButton.disabled = false;
    try {
      previous?.destroy();
    }
    finally {
      body.replaceChildren(next.element);
      linkHeading();
      frame.focus();
    }
  }

  function onKeydown(event: KeyboardEvent): void {
    if (event.key === 'Escape' && !event.defaultPrevented && !event.isComposing && !closeButton.disabled && !isFilledSearch(event.target))
      close();
  }

  function open(next: DialogContent, from?: HTMLElement): void {
    if (isOpen) {
      put(next);
      return;
    }
    isOpen = true;
    opener = from;
    // Shown before the focus moves: a hidden element cannot take it.
    element.hidden = false;
    window.addEventListener('keydown', onKeydown);
    options.onOpen?.();
    put(next);
  }

  function returnFocus(to: HTMLElement | undefined): void {
    const target = to?.isConnected ? to : options.fallbackFocus?.();
    if (target?.isConnected)
      target.focus();
  }

  function close(): void {
    if (!isOpen)
      return;
    isOpen = false;
    window.removeEventListener('keydown', onKeydown);
    const closing = content;
    const returnTo = opener;
    content = undefined;
    opener = undefined;
    try {
      closing?.destroy();
    }
    finally {
      body.replaceChildren();
      title.textContent = '';
      frame.removeAttribute('aria-labelledby');
      element.hidden = true;
      options.onClose?.();
      returnFocus(returnTo);
    }
  }

  closeButton.addEventListener('click', close);

  return {
    close,
    element,
    isOpen: () => isOpen,
    open,
    setLocked: (locked) => {
      closeButton.disabled = locked;
    },
    show: next => open(next),
  };
}
