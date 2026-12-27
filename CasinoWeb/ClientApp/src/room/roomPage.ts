import type { Me } from '@/api';
import type { RoomStage } from '@/room/roomScene';
import type { SizableGame } from '@/room/stageSize';

import { h } from '@/dom';
import { FONT } from '@/room/art';
import { loadAvatar } from '@/room/avatar';
import { fitToContainer } from '@/room/stageSize';

/** What the room needs to start drawing. */
export interface RoomStageOptions {
  name: string;
  avatarUrl: string;
  /** Aborted when the room is left or gives up: a start still in progress must stop and leave nothing in the page. */
  signal: AbortSignal;
}

export interface MountedRoomStage {
  stage: RoomStage;
  destroy: () => void;
}

/** What the room page needs from the app. */
export interface RoomScreenDeps {
  /** Who walks in the room: the picture of the avatar and the name on its tag. */
  me: Pick<Me, 'avatarUrl' | 'name'>;
  /** Starts the drawing in the container, and answers once the first frame is there. Replaceable in tests, where there is no canvas. */
  mountStage?: (container: HTMLElement, options: RoomStageOptions) => Promise<MountedRoomStage>;
  /**
   * The room cannot run: no canvas support, its code failed to load, or it has not started after 15 seconds. Called at
   * most once; the room draws nothing after it.
   */
  onUnavailable: () => void;
  /** How long the room may take to draw its first frame (15 seconds) before it gives up. */
  startTimeoutMs?: number;
}

export interface RoomScreen {
  /** Fills the area the app gives the room (the window, or what is left under the header on a narrow one). */
  element: HTMLElement;
  destroy: () => void;
}

const START_TIMEOUT_MS = 15_000;
const FONT_TIMEOUT_MS = 3000;

/** The part of the running game this page uses. */
interface RunningGame extends SizableGame {
  destroy: (removeCanvas: boolean) => void;
}

/**
 * The pixel font has to be in before any text is measured or drawn: a canvas keeps the letters it drew in the font it
 * had at that moment. Not waited for long, and a font that cannot load leaves the fallback in its place.
 */
async function loadFont(name: string): Promise<void> {
  if (typeof document.fonts?.load !== 'function')
    return;
  let timer: ReturnType<typeof setTimeout> | undefined;
  const timeout = new Promise<void>((resolve) => {
    timer = setTimeout(resolve, FONT_TIMEOUT_MS);
  });
  // The second asks for the pieces of the font that the member's name needs (accents, other alphabets), which load apart.
  const loading = Promise.all([
    document.fonts.load(`700 16px "${FONT.family}"`),
    document.fonts.load(`700 12px "${FONT.family}"`, name),
  ]).then(() => {}, () => {});
  await Promise.race([loading, timeout]);
  clearTimeout(timer);
}

/** Answers the container's size once it has one: a canvas made inside a hidden or empty parent would stay 0 × 0. */
async function whenSized(container: HTMLElement, signal: AbortSignal): Promise<{ height: number; width: number }> {
  return new Promise((resolve, reject) => {
    // An abort that has already happened sends no event, so it is looked for first.
    signal.throwIfAborted();
    const size = (): { height: number; width: number } | undefined =>
      container.clientWidth > 0 && container.clientHeight > 0 ? { height: container.clientHeight, width: container.clientWidth } : undefined;
    const now = size();
    if (now) {
      resolve(now);
      return;
    }
    const observer = new ResizeObserver(() => {
      const sized = size();
      if (!sized)
        return;
      finish();
      resolve(sized);
    });
    function finish(): void {
      observer.disconnect();
      signal.removeEventListener('abort', cancel);
    }
    function cancel(): void {
      finish();
      reject(signal.reason);
    }
    signal.addEventListener('abort', cancel, { once: true });
    observer.observe(container);
  });
}

/**
 * Imported here, not at the top, so the login and closed pages (and the tests) never load Phaser; its code and the scene
 * come in one piece, while the member's picture and the font load beside it.
 */
async function mountPhaserStage(container: HTMLElement, options: RoomStageOptions): Promise<MountedRoomStage> {
  if (!document.createElement('canvas').getContext('2d'))
    throw new Error('This browser has no canvas to draw the room on.');
  const { signal } = options;
  const [{ default: Phaser }, { RoomScene }, avatar] = await Promise.all([
    import('phaser'),
    import('@/room/roomScene'),
    loadAvatar(options.avatarUrl),
    loadFont(options.name),
  ]);
  const { height, width } = await whenSized(container, signal);
  signal.throwIfAborted();

  return new Promise((resolve, reject) => {
    let game: RunningGame | undefined;
    let stopFitting: (() => void) | undefined;
    function destroy(): void {
      signal.removeEventListener('abort', cancel);
      stopFitting?.();
      stopFitting = undefined;
      game?.destroy(true);
      game = undefined;
    }
    function cancel(): void {
      destroy();
      reject(signal.reason);
    }
    signal.addEventListener('abort', cancel, { once: true });

    try {
      game = new Phaser.Game({
        audio: { noAudio: true },
        autoFocus: false,
        backgroundColor: getComputedStyle(document.documentElement).getPropertyValue('--color-bg').trim(),
        // Keys and pointer are the page's: Phaser would only add listeners of its own to the window.
        input: { keyboard: false, mouse: false, touch: false },
        parent: container,
        // The size is the container's, kept by `fitToContainer` in device pixels: Phaser's own `RESIZE` mode counts in CSS ones.
        scale: { expandParent: false, height, mode: Phaser.Scale.NONE, width },
        scene: new RoomScene({
          avatar,
          name: options.name,
          onReady: (stage) => {
            signal.removeEventListener('abort', cancel);
            resolve({ destroy, stage });
          },
        }),
        type: Phaser.AUTO,
      });
      stopFitting = fitToContainer(game, container);
    }
    catch (error) {
      destroy();
      throw error;
    }
  });
}

function key(label: string): HTMLElement {
  return h('kbd', { class: 'key' }, label);
}

/** The controls, for a device with a keyboard and a mouse (the stylesheet shows it only there). */
function renderHints(): HTMLElement {
  return h(
    'div',
    { class: 'room-hints', hidden: '' },
    h('span', {}, 'Move'),
    key('W'),
    key('A'),
    key('S'),
    key('D'),
    h('span', { class: 'room-hints-more' }, 'arrows or click the floor'),
    h('span', { 'aria-hidden': 'true', 'class': 'room-hints-separator' }, '|'),
    h('span', {}, 'Play'),
    key('E'),
  );
}

/**
 * The room page: the member's casino, drawn on a canvas that fills the area the app gives it. The canvas is only a
 * picture (every game and the lobby also open from the header), so it is hidden from assistive technology; the page adds
 * a line while the room loads and the keys it will answer to.
 */
export function renderRoomScreen(deps: RoomScreenDeps): RoomScreen {
  const { me, mountStage = mountPhaserStage, onUnavailable, startTimeoutMs = START_TIMEOUT_MS } = deps;
  const stageBox = h('div', { 'aria-hidden': 'true', 'class': 'room-stage' });
  const loading = h('p', { class: 'room-loading', role: 'status' }, 'Loading the room…');
  const hints = renderHints();
  const element = h('main', { class: 'room' }, stageBox, loading, hints);

  const starting = new AbortController();
  let phase: 'destroyed' | 'failed' | 'ready' | 'starting' = 'starting';
  let mounted: MountedRoomStage | undefined;

  const timer = setTimeout(giveUp, startTimeoutMs);

  /** Whatever started is stopped and what it drew is removed; a start still in progress sees the abort and undoes itself. */
  function stop(): void {
    clearTimeout(timer);
    starting.abort();
    mounted?.destroy();
    mounted = undefined;
    stageBox.replaceChildren();
  }

  function giveUp(): void {
    if (phase !== 'starting')
      return;
    phase = 'failed';
    stop();
    loading.remove();
    onUnavailable();
  }

  function destroy(): void {
    if (phase === 'destroyed')
      return;
    phase = 'destroyed';
    stop();
  }

  // An immediately called async function, so a `mountStage` that throws before it returns a promise gives up the same way.
  (async () => mountStage(stageBox, { avatarUrl: me.avatarUrl, name: me.name, signal: starting.signal }))().then(
    (result) => {
      // Too late: the room was left, or has already given up, while this was starting.
      if (phase !== 'starting') {
        result.destroy();
        return;
      }
      phase = 'ready';
      mounted = result;
      clearTimeout(timer);
      loading.remove();
      hints.hidden = false;
    },
    (error: unknown) => {
      // After the room gave up or was left, the start's own abort lands here: nothing to report.
      if (phase !== 'starting')
        return;
      console.error('The room could not start.', error);
      giveUp();
    },
  );

  return { destroy, element };
}
