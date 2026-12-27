/** What the sizing needs of the running game: its scale manager. */
export interface SizableGame {
  scale: {
    resize: (width: number, height: number) => unknown;
    setZoom: (zoom: number) => unknown;
  };
}

/** Calls `onChange` when the device pixel ratio changes: browser zoom, or a window moved to a screen with another ratio. */
function watchPixelRatio(onChange: () => void): () => void {
  // A query on the current ratio stops matching the moment the ratio changes, so each one is listened to once.
  let query: MediaQueryList | undefined;
  function listen(): void {
    query = window.matchMedia?.(`(resolution: ${window.devicePixelRatio}dppx)`);
    query?.addEventListener('change', changed, { once: true });
  }
  function changed(): void {
    onChange();
    listen();
  }
  listen();
  return () => query?.removeEventListener('change', changed);
}

/**
 * Keeps the game's canvas as large as its container, in device pixels. A screen with more device pixels than CSS pixels (a
 * phone, a laptop set to 150 %) then gets the picture drawn at its own resolution, instead of a small one that the browser
 * enlarges and blurs. Phaser's zoom brings the canvas back to the container's size in CSS pixels, and its display size is
 * that size, which is what the camera rule works in.
 *
 * Returns the function that stops following the container.
 */
export function fitToContainer(game: SizableGame, container: HTMLElement): () => void {
  let applied: { height: number; ratio: number; width: number } | undefined;

  function fit(): void {
    const { clientHeight: height, clientWidth: width } = container;
    // A hidden container has no size, and the canvas keeps the one it had.
    if (width === 0 || height === 0)
      return;
    const ratio = window.devicePixelRatio || 1;
    // Resizing a canvas empties it until the next frame: not done again for what was already done.
    if (applied?.width === width && applied.height === height && applied.ratio === ratio)
      return;
    applied = { height, ratio, width };
    game.scale.resize(Math.round(width * ratio), Math.round(height * ratio));
    // After the resize: the zoom sets the canvas's size in CSS pixels from the size it finds.
    game.scale.setZoom(1 / ratio);
  }

  fit();
  // The window's event comes before the frame is drawn, the observer's call after it: a window being dragged is sized by
  // the first, so the frame drawn next is already the right size. The observer is for a container that changes alone.
  window.addEventListener('resize', fit);
  const observer = new ResizeObserver(fit);
  observer.observe(container);
  const stopWatchingRatio = watchPixelRatio(fit);
  return () => {
    window.removeEventListener('resize', fit);
    observer.disconnect();
    stopWatchingRatio();
  };
}
