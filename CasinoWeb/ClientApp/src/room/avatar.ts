/** How long the member's picture may take before the room draws the plain circle instead. */
export const AVATAR_LOAD_TIMEOUT_MS = 4000;

export interface LoadAvatarOptions {
  timeoutMs?: number;
  /** Makes the image element. Replaceable in tests, where an image never loads. */
  createImage?: () => HTMLImageElement;
}

/**
 * Loads the member's picture, or answers `undefined` when it cannot be (a failed request, a picture that is not one, or
 * none within the time allowed), so the room never waits on it for long.
 *
 * It goes through an `<img>` with CORS, not through a `fetch` of Phaser's loader: the page's `img-src` allows Discord's
 * CDN while its `connect-src` does not, and a picture that was not fetched with CORS would taint the texture made from it.
 */
export async function loadAvatar(url: string, options: LoadAvatarOptions = {}): Promise<HTMLImageElement | undefined> {
  const { createImage = () => new Image(), timeoutMs = AVATAR_LOAD_TIMEOUT_MS } = options;
  return new Promise((resolve) => {
    const image = createImage();
    const timer = setTimeout(settle, timeoutMs, undefined);
    function settle(loaded: HTMLImageElement | undefined): void {
      clearTimeout(timer);
      image.onload = null;
      image.onerror = null;
      resolve(loaded);
    }
    image.onload = () => settle(image);
    image.onerror = () => settle(undefined);
    // Before `src`: the request is made by the assignment of `src`, and it is the request that carries the CORS mode.
    image.crossOrigin = 'anonymous';
    image.src = url;
  });
}

/** The square of a picture that fills the circle without squeezing it: the short side whole, centered on the long one. */
export function coverCrop(width: number, height: number): { size: number; x: number; y: number } {
  const size = Math.min(width, height);
  return { size, x: (width - size) / 2, y: (height - size) / 2 };
}

const segmenter = typeof Intl.Segmenter === 'function' ? new Intl.Segmenter(undefined, { granularity: 'grapheme' }) : undefined;

/** The characters a person sees: an emoji with its skin tone or a flag is one, where a string index would cut it in two. */
export function graphemes(text: string): string[] {
  return segmenter ? Array.from(segmenter.segment(text), part => part.segment) : Array.from(text);
}

/** The first character of the name in capitals, for the circle that stands in for a picture; `?` for a blank name. */
export function initialOf(name: string): string {
  const [first] = graphemes(name.trim());
  return first === undefined ? '?' : first.toUpperCase();
}

/**
 * The name as it fits the tag: unchanged when `fits` accepts it, otherwise the longest start of it that `fits` accepts
 * once an ellipsis follows. `fits` measures a text, so it must accept a shorter text whenever it accepts a longer one.
 */
export function fitName(name: string, fits: (text: string) => boolean): string {
  if (fits(name))
    return name;
  const parts = graphemes(name);
  let low = 0;
  let high = parts.length;
  while (low < high) {
    const middle = Math.ceil((low + high) / 2);
    if (fits(`${parts.slice(0, middle).join('')}…`))
      low = middle;
    else
      high = middle - 1;
  }
  return `${parts.slice(0, low).join('').trimEnd()}…`;
}
