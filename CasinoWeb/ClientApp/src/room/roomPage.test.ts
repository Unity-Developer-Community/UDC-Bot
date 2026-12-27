import { afterEach, describe, expect, it, vi } from 'vitest';

import type { MountedRoomStage, RoomScreen, RoomScreenDeps, RoomStageOptions } from '@/room/roomPage';

import { renderRoomScreen } from '@/room/roomPage';

const me = { avatarUrl: 'https://cdn.example/a.png', name: 'Pierre' };

function deferred<T>(): { promise: Promise<T>; reject: (reason: unknown) => void; resolve: (value: T) => void } {
  let resolve!: (value: T) => void;
  let reject!: (reason: unknown) => void;
  const promise = new Promise<T>((onResolve, onReject) => {
    resolve = onResolve;
    reject = onReject;
  });
  return { promise, reject, resolve };
}

function fakeMounted(): { destroy: ReturnType<typeof vi.fn>; mounted: MountedRoomStage } {
  const destroy = vi.fn();
  return { destroy, mounted: { destroy, stage: { setAvatarPosition: vi.fn() } } };
}

const screens: RoomScreen[] = [];

/** A room whose start the test finishes when it wants: `start.resolve` brings the first frame, `start.reject` refuses. */
function setup(deps: Partial<RoomScreenDeps> = {}) {
  const start = deferred<MountedRoomStage>();
  const mountStage = vi.fn(async (_container: HTMLElement, _options: RoomStageOptions) => start.promise);
  const onUnavailable = vi.fn();
  const screen = renderRoomScreen({ me, mountStage, onUnavailable, ...deps });
  screens.push(screen);
  const $ = <T extends HTMLElement>(selector: string): T | null => screen.element.querySelector<T>(selector);
  return { $, mountStage, onUnavailable, screen, start };
}

/** Lets the promises that are already answered run their handlers. */
async function settle(): Promise<void> {
  await vi.advanceTimersByTimeAsync(0);
}

describe('room screen', () => {
  afterEach(() => {
    for (const screen of screens.splice(0))
      screen.destroy();
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  it('is the page\'s main area, with the canvas box hidden from assistive technology', () => {
    const { $, screen } = setup();

    expect(screen.element.tagName).toBe('MAIN');
    expect(screen.element.classList.contains('room')).toBe(true);
    expect($('.room-stage')?.getAttribute('aria-hidden')).toBe('true');
  });

  it('starts the stage in its box with the member\'s picture and name', () => {
    const { $, mountStage } = setup();

    expect(mountStage).toHaveBeenCalledTimes(1);
    const [container, options] = mountStage.mock.calls[0]!;
    expect(container).toBe($('.room-stage'));
    expect(options.avatarUrl).toBe(me.avatarUrl);
    expect(options.name).toBe(me.name);
    expect(options.signal).toBeInstanceOf(AbortSignal);
    expect(options.signal.aborted).toBe(false);
  });

  it('says it is loading until the stage is ready, then shows the controls', async () => {
    vi.useFakeTimers();
    const { $, onUnavailable, start } = setup();

    expect($('.room-loading')?.textContent).toBe('Loading the room…');
    expect($('.room-loading')?.getAttribute('role')).toBe('status');
    expect($('.room-hints')?.hasAttribute('hidden')).toBe(true);

    start.resolve(fakeMounted().mounted);
    await settle();

    expect($('.room-loading')).toBeNull();
    expect($('.room-hints')?.hasAttribute('hidden')).toBe(false);
    expect(onUnavailable).not.toHaveBeenCalled();
  });

  it('tells the keys: move with W A S D, arrows or a click on the floor, play with E', () => {
    const { $ } = setup();

    const words = [...$('.room-hints')!.querySelectorAll('span')].map(span => span.textContent);
    const keys = [...$('.room-hints')!.querySelectorAll('kbd.key')].map(key => key.textContent);

    expect(words).toEqual(['Move', 'arrows or click the floor', '|', 'Play']);
    expect(keys).toEqual(['W', 'A', 'S', 'D', 'E']);
    expect($('.room-hints-separator')?.getAttribute('aria-hidden')).toBe('true');
  });

  it('carries no style attribute, which the page\'s content security policy would refuse', async () => {
    vi.useFakeTimers();
    const { screen, start } = setup();

    expect(screen.element.querySelectorAll('[style]')).toHaveLength(0);
    expect(screen.element.hasAttribute('style')).toBe(false);

    start.resolve(fakeMounted().mounted);
    await settle();

    expect(screen.element.querySelectorAll('[style]')).toHaveLength(0);
    expect(screen.element.hasAttribute('style')).toBe(false);
  });

  it('gives up once when the stage refuses to start, and draws nothing more', async () => {
    vi.useFakeTimers();
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => {});
    const { $, onUnavailable, screen, start } = setup();

    start.reject(new Error('the room\'s code did not load'));
    await settle();

    expect(onUnavailable).toHaveBeenCalledTimes(1);
    expect(consoleError).toHaveBeenCalledTimes(1);
    expect($('.room-loading')).toBeNull();
    expect($('.room-hints')?.hasAttribute('hidden')).toBe(true);
    expect($('.room-stage')?.childElementCount).toBe(0);

    await vi.advanceTimersByTimeAsync(60_000);
    screen.destroy();
    expect(onUnavailable).toHaveBeenCalledTimes(1);
  });

  it('gives up too when the stage cannot even be asked to start', async () => {
    vi.spyOn(console, 'error').mockImplementation(() => {});
    const onUnavailable = vi.fn();
    screens.push(renderRoomScreen({
      me,
      mountStage: () => {
        throw new Error('no canvas');
      },
      onUnavailable,
    }));

    await vi.waitFor(() => expect(onUnavailable).toHaveBeenCalledTimes(1));
  });

  it('gives up once when no first frame has come after 15 seconds, and stops the start', async () => {
    vi.useFakeTimers();
    const { mountStage, onUnavailable, screen, start } = setup();
    const { signal } = mountStage.mock.calls[0]![1];

    await vi.advanceTimersByTimeAsync(14_999);
    expect(onUnavailable).not.toHaveBeenCalled();
    expect(signal.aborted).toBe(false);

    await vi.advanceTimersByTimeAsync(1);
    expect(onUnavailable).toHaveBeenCalledTimes(1);
    expect(signal.aborted).toBe(true);

    start.reject(signal.reason);
    await vi.advanceTimersByTimeAsync(60_000);
    screen.destroy();
    expect(onUnavailable).toHaveBeenCalledTimes(1);
  });

  it('waits as long as it is told to before giving up', async () => {
    vi.useFakeTimers();
    const { onUnavailable } = setup({ startTimeoutMs: 2000 });

    await vi.advanceTimersByTimeAsync(1999);
    expect(onUnavailable).not.toHaveBeenCalled();
    await vi.advanceTimersByTimeAsync(1);
    expect(onUnavailable).toHaveBeenCalledTimes(1);
  });

  it('destroys a stage that is ready only after the room gave up, and shows no controls', async () => {
    vi.useFakeTimers();
    const { $, onUnavailable, start } = setup();
    const late = fakeMounted();

    await vi.advanceTimersByTimeAsync(15_000);
    expect(onUnavailable).toHaveBeenCalledTimes(1);

    start.resolve(late.mounted);
    await settle();

    expect(late.destroy).toHaveBeenCalledTimes(1);
    expect($('.room-hints')?.hasAttribute('hidden')).toBe(true);
    expect(onUnavailable).toHaveBeenCalledTimes(1);
  });

  it('destroys its stage once, however many times it is destroyed, and keeps no timer', async () => {
    vi.useFakeTimers();
    const { onUnavailable, screen, start } = setup();
    const running = fakeMounted();
    start.resolve(running.mounted);
    await settle();

    screen.destroy();
    screen.destroy();

    expect(running.destroy).toHaveBeenCalledTimes(1);
    expect(vi.getTimerCount()).toBe(0);
    await vi.advanceTimersByTimeAsync(60_000);
    expect(onUnavailable).not.toHaveBeenCalled();
  });

  it('can be destroyed before the stage is ready: the start is stopped, a late stage is destroyed, nothing is reported', async () => {
    vi.useFakeTimers();
    const { mountStage, onUnavailable, screen, start } = setup();
    const { signal } = mountStage.mock.calls[0]![1];
    const late = fakeMounted();

    screen.destroy();
    screen.destroy();
    expect(signal.aborted).toBe(true);
    expect(vi.getTimerCount()).toBe(0);

    start.resolve(late.mounted);
    await vi.advanceTimersByTimeAsync(60_000);

    expect(late.destroy).toHaveBeenCalledTimes(1);
    expect(onUnavailable).not.toHaveBeenCalled();
  });

  it('allows the app to destroy it from inside `onUnavailable`, as the app does', async () => {
    vi.useFakeTimers();
    let room: RoomScreen | undefined;
    const onUnavailable = vi.fn(() => room?.destroy());
    const start = deferred<MountedRoomStage>();
    room = renderRoomScreen({ me, mountStage: async () => start.promise, onUnavailable });
    screens.push(room);

    await vi.advanceTimersByTimeAsync(15_000);

    expect(onUnavailable).toHaveBeenCalledTimes(1);
  });

  it('gives up at once, without loading anything, where the browser has no canvas', async () => {
    vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue(null);
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => {});
    const onUnavailable = vi.fn();

    screens.push(renderRoomScreen({ me, onUnavailable }));

    await vi.waitFor(() => expect(onUnavailable).toHaveBeenCalledTimes(1));
    expect(consoleError).toHaveBeenCalledTimes(1);
  });
});
