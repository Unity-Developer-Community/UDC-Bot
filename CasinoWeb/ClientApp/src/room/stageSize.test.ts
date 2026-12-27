import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import type { SizableGame } from '@/room/stageSize';

import { fitToContainer } from '@/room/stageSize';

/** Stands in for the browser's observer: the test decides when the container "changes size". */
class FakeResizeObserver {
  static made: FakeResizeObserver[] = [];
  disconnected = false;
  observed: Element | undefined;
  private readonly callback: () => void;

  constructor(callback: () => void) {
    this.callback = callback;
    FakeResizeObserver.made.push(this);
  }

  disconnect(): void {
    this.disconnected = true;
  }

  fire(): void {
    this.callback();
  }

  observe(target: Element): void {
    this.observed = target;
  }
}

/** A query on the pixel ratio: it keeps its one listener, and, like a `{ once: true }` one, drops it when it fires. */
class FakeQuery {
  static made: FakeQuery[] = [];
  listener: (() => void) | undefined;
  readonly media: string;

  constructor(media: string) {
    this.media = media;
    FakeQuery.made.push(this);
  }

  addEventListener(_type: string, listener: () => void): void {
    this.listener = listener;
  }

  fire(): void {
    const { listener } = this;
    this.listener = undefined;
    listener?.();
  }

  removeEventListener(_type: string, listener: () => void): void {
    if (this.listener === listener)
      this.listener = undefined;
  }
}

function latest<T>(items: T[]): T {
  const item = items.at(-1);
  if (item === undefined)
    throw new Error('Nothing was made.');
  return item;
}

function container(width: number, height: number): HTMLElement {
  const element = document.createElement('div');
  resize(element, width, height);
  return element;
}

function resize(element: HTMLElement, width: number, height: number): void {
  Object.defineProperty(element, 'clientWidth', { configurable: true, value: width });
  Object.defineProperty(element, 'clientHeight', { configurable: true, value: height });
}

/** A game that writes down what it is asked, in order. */
function recordingGame(): { calls: string[]; game: SizableGame } {
  const calls: string[] = [];
  return {
    calls,
    game: {
      scale: {
        resize: (width, height) => calls.push(`resize ${width}x${height}`),
        setZoom: zoom => calls.push(`zoom ${zoom}`),
      },
    },
  };
}

/** What a test started and has not stopped: the window's listener would outlive the test and answer the next one's events. */
const running: Array<() => void> = [];

function follow(game: SizableGame, element: HTMLElement): () => void {
  const stop = fitToContainer(game, element);
  running.push(stop);
  return stop;
}

describe('fitToContainer', () => {
  beforeEach(() => {
    FakeResizeObserver.made = [];
    FakeQuery.made = [];
    vi.stubGlobal('ResizeObserver', FakeResizeObserver);
    vi.stubGlobal('matchMedia', (media: string) => new FakeQuery(media));
    vi.stubGlobal('devicePixelRatio', 1);
  });

  afterEach(() => {
    for (const stop of running.splice(0))
      stop();
    vi.unstubAllGlobals();
  });

  it('makes the canvas the container\'s size in device pixels, then brings it back to CSS pixels with the zoom', () => {
    vi.stubGlobal('devicePixelRatio', 2);
    const { calls, game } = recordingGame();

    follow(game, container(640, 360));

    expect(calls).toEqual(['resize 1280x720', 'zoom 0.5']);
  });

  it('counts a CSS pixel as one device pixel on an ordinary screen', () => {
    const { calls, game } = recordingGame();

    follow(game, container(1280, 720));

    expect(calls).toEqual(['resize 1280x720', 'zoom 1']);
  });

  it('rounds to whole device pixels', () => {
    vi.stubGlobal('devicePixelRatio', 1.25);
    const { calls, game } = recordingGame();

    follow(game, container(1279, 719));

    expect(calls).toEqual(['resize 1599x899', 'zoom 0.8']);
  });

  it('watches the container, and sizes again when it changes', () => {
    const { calls, game } = recordingGame();
    const element = container(800, 600);
    follow(game, element);
    calls.length = 0;

    resize(element, 1000, 500);
    latest(FakeResizeObserver.made).fire();

    expect(latest(FakeResizeObserver.made).observed).toBe(element);
    expect(calls).toEqual(['resize 1000x500', 'zoom 1']);
  });

  it('sizes again when the window is resized, and not again when the observer then reports the same size', () => {
    const { calls, game } = recordingGame();
    const element = container(800, 600);
    follow(game, element);
    calls.length = 0;

    resize(element, 900, 650);
    window.dispatchEvent(new Event('resize'));
    expect(calls).toEqual(['resize 900x650', 'zoom 1']);

    latest(FakeResizeObserver.made).fire();
    expect(calls).toHaveLength(2);
  });

  it('does not resize a canvas whose size and ratio have not changed', () => {
    const { calls, game } = recordingGame();
    follow(game, container(800, 600));
    calls.length = 0;

    latest(FakeResizeObserver.made).fire();
    window.dispatchEvent(new Event('resize'));
    latest(FakeQuery.made).fire();

    expect(calls).toEqual([]);
  });

  it('sizes again when the pixel ratio changes, and watches the new ratio from then on', () => {
    const { calls, game } = recordingGame();
    follow(game, container(800, 600));
    expect(latest(FakeQuery.made).media).toBe('(resolution: 1dppx)');
    calls.length = 0;

    vi.stubGlobal('devicePixelRatio', 3);
    latest(FakeQuery.made).fire();

    expect(calls).toEqual(['resize 2400x1800', 'zoom 0.3333333333333333']);
    expect(FakeQuery.made).toHaveLength(2);
    expect(latest(FakeQuery.made).media).toBe('(resolution: 3dppx)');
    expect(latest(FakeQuery.made).listener).toBeTypeOf('function');
  });

  it('leaves a container with no size alone until it has one', () => {
    const { calls, game } = recordingGame();
    const element = container(0, 0);

    follow(game, element);
    expect(calls).toEqual([]);

    resize(element, 390, 700);
    latest(FakeResizeObserver.made).fire();
    expect(calls).toEqual(['resize 390x700', 'zoom 1']);
  });

  it('stops watching the container, the window and the pixel ratio when told to', () => {
    const { calls, game } = recordingGame();
    const element = container(800, 600);
    const stop = follow(game, element);
    calls.length = 0;

    stop();
    resize(element, 1000, 700);
    window.dispatchEvent(new Event('resize'));

    expect(latest(FakeResizeObserver.made).disconnected).toBe(true);
    expect(latest(FakeQuery.made).listener).toBeUndefined();
    expect(calls).toEqual([]);
  });

  it('works in a browser that cannot query the pixel ratio', () => {
    vi.stubGlobal('matchMedia', undefined);
    const { calls, game } = recordingGame();

    follow(game, container(800, 600));

    expect(calls).toEqual(['resize 800x600', 'zoom 1']);
  });
});
