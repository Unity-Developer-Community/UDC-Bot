import type { Me } from '@/api';
import type { ConnectionStatus } from '@/connection';
import type { DailyClaim } from '@/protocol';

import { h } from '@/dom';
import { refusalMessage } from '@/views/refusal';

const STATUS_TEXT: Record<ConnectionStatus, string> = {
  connected: 'Connected',
  connecting: 'Connecting…',
  idle: '',
  offline: 'Offline',
  reconnecting: 'Reconnecting…',
};

const SVG_NS = 'http://www.w3.org/2000/svg';

interface PixelIcon {
  paths: readonly string[];
  /** Filled instead of outlined. */
  solid?: boolean;
}

// A shape next to the text, so the state never rests on color alone. The drawings are the HUD board's: strokes on whole
// pixels (`crispEdges`), in the chip's text color.
const STATUS_ICON: Record<ConnectionStatus, PixelIcon> = {
  connected: { paths: ['M5 5h8v8H5z'], solid: true },
  connecting: { paths: ['M5 5h8v8H5z'] },
  idle: { paths: [] },
  offline: { paths: ['M4 4l10 10', 'M14 4L4 14'] },
  reconnecting: { paths: ['M15 9a6 6 0 1 1-2-4.5', 'M14 2v4h-4'] },
};

const LOGOUT_ICON: PixelIcon = { paths: ['M7 3H3v12h4', 'M11 5l4 4-4 4', 'M15 9H7'] };

/** `h()` makes HTML elements only, and an icon is an SVG one. */
function pixelIcon({ paths, solid = false }: PixelIcon): SVGSVGElement {
  const svg = document.createElementNS(SVG_NS, 'svg');
  svg.setAttribute('aria-hidden', 'true');
  svg.setAttribute('class', 'icon');
  svg.setAttribute('fill', solid ? 'currentColor' : 'none');
  svg.setAttribute('height', '18');
  svg.setAttribute('shape-rendering', 'crispEdges');
  svg.setAttribute('stroke', 'currentColor');
  svg.setAttribute('stroke-width', '2');
  svg.setAttribute('viewBox', '0 0 18 18');
  svg.setAttribute('width', '18');
  for (const data of paths) {
    const path = document.createElementNS(SVG_NS, 'path');
    path.setAttribute('d', data);
    svg.append(path);
  }
  return svg;
}

export function formatBalance(balance: number | null): string {
  return balance === null ? '—' : balance.toLocaleString('en-US');
}

/** The time left as shown on the button: `5h 12m`, `12m`, `45s`. Minutes round up, so the text never reads 0m before the claim. */
export function formatCountdown(seconds: number): string {
  if (seconds < 60)
    return `${Math.max(0, Math.ceil(seconds))}s`;
  const minutes = Math.ceil(seconds / 60);
  return minutes < 60 ? `${minutes}m` : `${Math.floor(minutes / 60)}h ${minutes % 60}m`;
}

const TOAST_MS = 4000;

export interface HeaderOptions {
  /** Claims the daily reward. Without one the header shows no daily button. */
  onClaim?: () => Promise<DailyClaim>;
  /** Opens the lobby list. Without one the header shows no `Lobby` button, as on the closed page. */
  onLobby?: () => void;
  /** The clock of the countdown, in milliseconds. */
  now?: () => number;
}

export interface Header {
  element: HTMLElement;
  /** Adds tokens to the shown balance without taking the server's, which may already hold a result still being animated. */
  addTokens: (tokens: number) => void;
  /** The `Lobby` button, when there is one: the focus returns to it when the dialog it opened closes (a click does not focus a button in every browser). */
  lobbyButton: HTMLButtonElement | undefined;
  setBalance: (balance: number) => void;
  setStatus: (status: ConnectionStatus) => void;
  /** Shows a short notice under the header for a few seconds. */
  showToast: (text: string) => void;
}

export function renderHeader(me: Me, onLogout: () => void, options: HeaderOptions = {}): Header {
  const { onClaim, onLobby } = options;
  const now = options.now ?? Date.now;
  const status = h('span', { 'class': 'status', 'data-status': 'idle', 'role': 'status' });
  status.hidden = true;

  // The unit is smaller than the amount, so it is an element of its own; the text of the whole stays `1,240 tokens`.
  const balance = h('span', { 'class': 'balance', 'data-testid': 'balance' });
  function showBalance(value: number | null): void {
    balance.replaceChildren(...(value === null ? [formatBalance(null)] : [`${formatBalance(value)} `, h('span', { class: 'balance-unit' }, 'tokens')]));
  }
  showBalance(me.balance);

  let shownBalance = me.balance;

  // The server sends the seconds left and the deadline is set on this clock, so a wrong clock on the player's machine
  // cannot show a wrong countdown.
  let dailyTokens = me.daily?.tokens ?? 0;
  let deadline = now() + (me.daily?.secondsUntilNext ?? 0) * 1000;
  let ticker: ReturnType<typeof setInterval> | undefined;
  let claiming = false;
  const dailyButton = h('button', { 'class': 'button', 'data-testid': 'daily', 'type': 'button' });
  const hasDaily = Boolean(me.daily && onClaim);
  const toast = h('p', { 'class': 'toast', 'data-testid': 'toast', 'role': 'status' });
  toast.hidden = true;
  let toastTimer: ReturnType<typeof setTimeout> | undefined;

  function secondsLeft(): number {
    return Math.ceil((deadline - now()) / 1000);
  }

  function renderDaily(): void {
    const left = secondsLeft();
    const ready = left <= 0;
    dailyButton.textContent = ready ? `Claim ${formatBalance(dailyTokens)} tokens` : `Next daily in ${formatCountdown(left)}`;
    dailyButton.disabled = !ready || claiming;
    dailyButton.className = ready ? 'button' : 'button secondary';
    if (ready && ticker !== undefined) {
      clearInterval(ticker);
      ticker = undefined;
    }
  }

  function startCountdown(seconds: number): void {
    deadline = now() + seconds * 1000;
    if (ticker !== undefined)
      clearInterval(ticker);
    ticker = secondsLeft() > 0 ? setInterval(renderDaily, 1000) : undefined;
    renderDaily();
  }

  function showToast(text: string): void {
    clearTimeout(toastTimer);
    toast.textContent = text;
    toast.hidden = false;
    toastTimer = setTimeout(() => {
      toast.hidden = true;
      toast.textContent = '';
    }, TOAST_MS);
  }

  function setBalance(next: number): void {
    shownBalance = next;
    showBalance(next);
  }

  // The server's balance already holds the result of a hand or a spin whose animation may still be running, which the games hold
  // back until it ends: tokens that arrive meanwhile (a claim, a gift) are added to what is shown instead.
  function addTokens(tokens: number): void {
    if (shownBalance !== null)
      setBalance(shownBalance + tokens);
  }

  dailyButton.addEventListener('click', () => {
    if (!onClaim || claiming)
      return;
    claiming = true;
    renderDaily();
    void onClaim().then((claim) => {
      dailyTokens = claim.daily.tokens;
      // At least a second for notYet: a countdown of 0 would turn the button straight back into the claim button.
      startCountdown(claim.status === 'ok' ? claim.daily.secondsUntilNext : Math.max(1, claim.daily.secondsUntilNext));
      if (claim.status === 'ok') {
        addTokens(claim.awarded);
        showToast(`Daily reward: +${formatBalance(claim.awarded)} tokens`);
      }
      else {
        showToast(`Already claimed. Next daily in ${formatCountdown(secondsLeft())}`);
      }
    }, (error: unknown) => showToast(refusalMessage(error, 'Could not claim the daily reward. Check your connection and try again.'))).finally(() => {
      claiming = false;
      renderDaily();
    });
  });
  if (hasDaily)
    startCountdown(me.daily?.secondsUntilNext ?? 0);

  // The label is hidden below 640 px, where the icon alone stands for it, but stays the button's name.
  const logoutButton = h('button', { class: 'button secondary logout', type: 'button' }, pixelIcon(LOGOUT_ICON), h('span', { class: 'logout-label' }, 'Log out'));
  logoutButton.addEventListener('click', onLogout);

  const lobbyButton = onLobby ? h('button', { 'class': 'button', 'data-testid': 'lobby', 'type': 'button' }, 'Lobby') : undefined;
  lobbyButton?.addEventListener('click', () => onLobby?.());

  const avatar = h('img', { alt: '', class: 'avatar', height: '40', src: me.avatarUrl, width: '40' });

  // The player and the status stand on the left, the buttons on the right, and nothing between them: the room's sign is there.
  const element = h(
    'header',
    { class: 'header' },
    h('div', { class: 'player' }, avatar, h('div', { class: 'player-info' }, h('span', { class: 'player-name' }, me.name), balance)),
    status,
    h('div', { class: 'header-actions' }, ...(lobbyButton ? [lobbyButton] : []), ...(hasDaily ? [dailyButton] : []), logoutButton),
    toast,
  );

  return {
    element,
    addTokens,
    lobbyButton,
    setBalance,
    setStatus(next) {
      status.hidden = next === 'idle';
      status.dataset.status = next;
      status.replaceChildren(pixelIcon(STATUS_ICON[next]), h('span', {}, STATUS_TEXT[next]));
    },
    showToast,
  };
}
