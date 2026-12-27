import { afterEach, describe, expect, it, vi } from 'vitest';

import { coverCrop, fitName, graphemes, initialOf, loadAvatar } from '@/room/avatar';

/** A stand-in for an image that never loads by itself: the test decides when it answers, and sees what was set in what order. */
class FakeImage {
  readonly calls: string[] = [];
  onerror: (() => void) | null = null;
  onload: (() => void) | null = null;
  private cors: string | null = null;
  private source = '';

  get crossOrigin(): string | null {
    return this.cors;
  }

  set crossOrigin(value: string | null) {
    this.cors = value;
    this.calls.push(`crossOrigin=${value}`);
  }

  get src(): string {
    return this.source;
  }

  set src(value: string) {
    this.source = value;
    this.calls.push(`src=${value}`);
  }
}

function fakeImage(): { calls: string[]; element: HTMLImageElement; image: FakeImage } {
  const image = new FakeImage();
  return { calls: image.calls, element: image as unknown as HTMLImageElement, image };
}

const FAMILY = '👨‍👩‍👧‍👦';
const FLAG = '🇫🇷';

describe('loadAvatar', () => {
  afterEach(() => vi.useRealTimers());

  it('answers the image once it loads, having asked for CORS before it set the source', async () => {
    const { calls, element, image } = fakeImage();

    const loading = loadAvatar('https://cdn.example/a.png', { createImage: () => element });
    image.onload?.();

    await expect(loading).resolves.toBe(element);
    expect(calls).toEqual(['crossOrigin=anonymous', 'src=https://cdn.example/a.png']);
  });

  it('answers nothing when the picture fails to load', async () => {
    const { element, image } = fakeImage();

    const loading = loadAvatar('https://cdn.example/missing.png', { createImage: () => element });
    image.onerror?.();

    await expect(loading).resolves.toBeUndefined();
  });

  it('answers nothing when the picture does not arrive within the time allowed, and drops a late one', async () => {
    vi.useFakeTimers();
    const { element, image } = fakeImage();

    const loading = loadAvatar('https://cdn.example/slow.png', { createImage: () => element, timeoutMs: 3000 });
    await vi.advanceTimersByTimeAsync(2999);
    expect(image.onload).not.toBeNull();
    await vi.advanceTimersByTimeAsync(1);

    await expect(loading).resolves.toBeUndefined();
    expect(image.onload).toBeNull();
    expect(image.onerror).toBeNull();
  });

  it('does not keep a timer running once the picture has loaded', async () => {
    vi.useFakeTimers();
    const { element, image } = fakeImage();

    const loading = loadAvatar('https://cdn.example/a.png', { createImage: () => element });
    image.onload?.();
    await loading;

    expect(vi.getTimerCount()).toBe(0);
  });
});

describe('coverCrop', () => {
  it('keeps a square picture whole', () => {
    expect(coverCrop(128, 128)).toEqual({ size: 128, x: 0, y: 0 });
  });

  it('cuts the sides of a wide picture and the top and bottom of a tall one, evenly', () => {
    expect(coverCrop(200, 100)).toEqual({ size: 100, x: 50, y: 0 });
    expect(coverCrop(100, 300)).toEqual({ size: 100, x: 0, y: 100 });
  });
});

describe('initialOf', () => {
  it('gives the first letter in capitals', () => {
    expect(initialOf('ada')).toBe('A');
    expect(initialOf('  éva')).toBe('É');
    expect(initialOf('ñandú')).toBe('Ñ');
  });

  it('gives a whole emoji, a whole sequence of them and a whole flag, never half a pair', () => {
    expect(initialOf('😀 fun')).toBe('😀');
    expect(initialOf(`${FAMILY} family`)).toBe(FAMILY);
    expect(initialOf(`${FLAG} France`)).toBe(FLAG);
  });

  it('gives a whole CJK character', () => {
    expect(initialOf('日本語の名前')).toBe('日');
  });

  it('gives a question mark for a blank name', () => {
    expect(initialOf('')).toBe('?');
    expect(initialOf('   ')).toBe('?');
  });
});

describe('fitName', () => {
  /** A width: 2 for a wide character (CJK, emoji) and 1 for any other, per whole character. */
  const width = (text: string): number => graphemes(text).reduce((sum, part) => sum + ((part.codePointAt(0) ?? 0) > 0x2E80 ? 2 : 1), 0);

  it('leaves a name that fits as it is', () => {
    expect(fitName('Pierre', text => width(text) <= 12)).toBe('Pierre');
    expect(fitName('', () => true)).toBe('');
  });

  it('cuts a long name where an ellipsis still fits, without a space before it', () => {
    expect(fitName('Unity developer community', text => width(text) <= 10)).toBe('Unity dev…');
    expect(fitName('Unity developer community', text => width(text) <= 7)).toBe('Unity…');
    expect(fitName('abcdefghijklmnop', text => width(text) <= 8)).toBe('abcdefg…');
  });

  it('never cuts an emoji, a family of them or a flag in two', () => {
    const name = `${FAMILY}${FLAG}😀😀😀😀😀😀`;

    for (let limit = 1; limit < width(name); limit++) {
      const fitted = fitName(name, text => width(text) <= limit);
      const kept = fitted.slice(0, -1);
      expect(fitted.endsWith('…'), `limit ${limit}`).toBe(true);
      expect(name.startsWith(kept), `limit ${limit}`).toBe(true);
      expect(graphemes(name).slice(0, graphemes(kept).length).join(''), `limit ${limit}`).toBe(kept);
      expect(width(fitted), `limit ${limit}`).toBeLessThanOrEqual(Math.max(limit, 1));
    }
    expect(fitName(name, text => width(text) <= 7)).toBe(`${FAMILY}${FLAG}😀…`);
    expect(fitName(name, text => width(text) <= width(name))).toBe(name);
  });

  it('fits a name of 32 characters mixing letters, emoji and CJK into a tag', () => {
    const name = 'Pierre🎰日本語のなまえがとてもながいですよ😀abcdef';
    const fitted = fitName(name, text => width(text) <= 24);

    expect(width(fitted)).toBeLessThanOrEqual(24);
    expect(fitted.endsWith('…')).toBe(true);
    expect(name.startsWith(fitted.slice(0, -1))).toBe(true);
  });

  it('answers only an ellipsis when not even a letter fits', () => {
    expect(fitName('abc', () => false)).toBe('…');
  });
});
