import type { Rect } from '@/room/layout';

import { FLOOR_TOP, ROOM, RUNNER, SIGN } from '@/room/layout';

/**
 * The room's pictures, drawn on 2D canvases: bitmaps as rows of characters, and the colors of everything the room
 * paints. Like the slot symbols these are pictures, not interface colors, so they do not come from the theme tokens.
 * The numbers come from the board `Room concept` (`CasinoRoom`).
 */
export const COLORS = {
  avatarEdge: '#1b1030',
  avatarFill: '#8fd3ff',
  avatarInitial: '#1b1030',
  avatarRing: '#ffd966',
  cardOutline: 'rgba(244, 238, 219, 0.55)',
  chips: ['#e3202c', '#f4eedb', '#3b82f6', '#1b1030'],
  felt: '#1f6b4a',
  feltShadow: '#154d35',
  floorDark: '#4a1430',
  floorLight: '#561a39',
  highlight: '#ffd966',
  highlightEdge: '#8a6a1c',
  label: '#f4eedb',
  runner: '#6e1d3b',
  runnerEdge: '#e7b93e',
  runnerStripe: 'rgba(231, 185, 62, 0.35)',
  signFill: '#1b1030',
  signFrame: '#e7b93e',
  signText: '#ffd966',
  stool: '#2a1a4a',
  stoolTop: '#e7b93e',
  tableEdge: '#3d1f0e',
  tableRim: '#6b3a1f',
  tagArrow: '#ffd966',
  tagFill: '#ffd966',
  tagText: '#1b1030',
  trim: '#e7b93e',
  trimShadow: '#8a6a1c',
  wall: '#2a1a4a',
  wallStripe: 'rgba(0, 0, 0, 0.22)',
} as const;

/** The pixel font of the room's texts; the page loads it, and the stack stands in for it until it has arrived. */
export const FONT = {
  family: 'Pixelify Sans Variable',
  stack: '"Pixelify Sans Variable", system-ui, sans-serif',
} as const;

export interface Bitmap {
  /** One character per pixel: `.` is transparent, any other is a key of `palette`. */
  palette: Readonly<Record<string, string>>;
  /** How many canvas pixels one picture pixel covers. */
  pixel: number;
  rows: readonly string[];
}

export const MACHINE: Bitmap = {
  palette: { G: '#8a6a1c', R: '#7a1426', b: '#5ad1ff', c: '#e3202c', g: '#e7b93e', k: '#1b1030', l: '#c9bce0', m: '#e3202c', r: '#b3243a', w: '#f4eedb', y: '#ffd43b' },
  pixel: 4,
  rows: [
    '..kkkkkkkkkk..',
    '.kggggggggggk.',
    '.kgGGGGGGGGgk.',
    '.kkkkkkkkkkkkm',
    '.krrrrrrrrrrkl',
    '.krkkkkkkkkrkl',
    '.krkwwwwwwkrkl',
    '.krkccyybbkrkl',
    '.krkccyybbkrkl',
    '.krkwwwwwwkrkl',
    '.krkkkkkkkkrk.',
    '.krrrrrrrrrrk.',
    '.kRRggggggRRk.',
    '.kRRGGGGGGRRk.',
    '.krrrrrrrrrrk.',
    '.krrrRRRRrrrk.',
    '.krrrRkkRrrrk.',
    '.krrrrrrrrrrk.',
    '.kRRRRRRRRRRk.',
    '.kkkkkkkkkkkk.',
    '..kGGGGGGGGk..',
    '..kkkkkkkkkk..',
  ],
};

export const PLANT: Bitmap = {
  palette: { G: '#2a7a38', b: '#8a4a2a', g: '#3fa34d', k: '#1b1030' },
  pixel: 4,
  rows: [
    '..gg.g..',
    '.gGgggg.',
    'gggGgGgg',
    '.gGgggG.',
    '..gggg..',
    '...kk...',
    '.kbbbbk.',
    '.kbbbbk.',
    '..kbbk..',
    '..kkkk..',
  ],
};

/** The figure behind each table, in the dealer's colors. */
export const DEALER: Bitmap = {
  palette: { h: '#1b1030', k: '#1b1030', p: '#1b1030', s: '#e0ac69', t: '#f4eedb' },
  pixel: 3,
  rows: [
    '..kkkkkk..',
    '.khhhhhhk.',
    'khhhhhhhhk',
    'khsssssshk',
    'kskssssksk',
    'kssssssssk',
    '.kssssssk.',
    'kttttttttk',
    'ksttttttsk',
    'ksttttttsk',
    '.kttttttk.',
    '.kppkkppk.',
    '.kpk..kpk.',
    '.kkk..kkk.',
  ],
};

/** What a canvas context must offer to paint these pictures; the real 2D context does. */
export type Painter = Pick<CanvasRenderingContext2D, 'fillRect' | 'fillStyle'>;

export function bitmapSize(bitmap: Bitmap): { height: number; width: number } {
  return { height: bitmap.rows.length * bitmap.pixel, width: (bitmap.rows[0]?.length ?? 0) * bitmap.pixel };
}

export function paintBitmap(context: Painter, bitmap: Bitmap): void {
  const { palette, pixel, rows } = bitmap;
  rows.forEach((row, y) => {
    for (let x = 0; x < row.length; x++) {
      const color = palette[row.charAt(x)];
      if (color !== undefined)
        fill(context, color, x * pixel, y * pixel, pixel, pixel);
    }
  });
}

function fill(context: Painter, color: string, x: number, y: number, width: number, height: number): void {
  context.fillStyle = color;
  context.fillRect(x, y, width, height);
}

/** The board's pixel frame: a border `edge` thick on the four sides, corners left out. */
function frame(context: Painter, rect: Rect, edge: number, color: string): void {
  fill(context, color, rect.x - edge, rect.y, rect.width + 2 * edge, rect.height);
  fill(context, color, rect.x, rect.y - edge, rect.width, rect.height + 2 * edge);
}

/** The trim (8 px) and its shadow (4 px) sit between the wall and the floor. */
const TRIM_TOP = FLOOR_TOP - 12;
const FLOOR_SQUARE = 32;

/** The wall, trim, floor, carpet runner and the sign's frame: everything that never moves and nothing stands behind. */
export function paintBackdrop(context: Painter): void {
  const { height, width } = ROOM;
  fill(context, COLORS.wall, 0, 0, width, TRIM_TOP);
  for (let x = 0; x < width; x += 64)
    fill(context, COLORS.wallStripe, x, 0, 4, TRIM_TOP);
  fill(context, COLORS.trimShadow, 0, TRIM_TOP + 8, width, 4);
  fill(context, COLORS.trim, 0, TRIM_TOP, width, 8);

  for (let row = 0; FLOOR_TOP + row * FLOOR_SQUARE < height; row++) {
    for (let column = 0; column * FLOOR_SQUARE < width; column++) {
      const y = FLOOR_TOP + row * FLOOR_SQUARE;
      fill(context, (row + column) % 2 === 1 ? COLORS.floorLight : COLORS.floorDark, column * FLOOR_SQUARE, y, FLOOR_SQUARE, Math.min(FLOOR_SQUARE, height - y));
    }
  }

  fill(context, COLORS.runner, RUNNER.x, RUNNER.y, RUNNER.width, RUNNER.height);
  for (let y = RUNNER.y; y < height; y += 32)
    fill(context, COLORS.runnerStripe, RUNNER.x, y, RUNNER.width, 4);
  fill(context, COLORS.runnerEdge, RUNNER.x, RUNNER.y, 4, RUNNER.height);
  fill(context, COLORS.runnerEdge, RUNNER.x + RUNNER.width - 4, RUNNER.y, 4, RUNNER.height);

  frame(context, SIGN, 4, COLORS.signFrame);
  fill(context, COLORS.signFill, SIGN.x, SIGN.y, SIGN.width, SIGN.height);
}

/** A blackjack table at the origin (260 × 140): rim, felt, a row of chips and three card outlines. Its label is text. */
export function paintTable(context: Painter): void {
  frame(context, { height: 132, width: 252, x: 4, y: 4 }, 4, COLORS.tableEdge);
  fill(context, COLORS.tableRim, 4, 4, 252, 132);
  fill(context, COLORS.felt, 18, 16, 224, 108);
  fill(context, COLORS.feltShadow, 18, 16, 224, 4);
  COLORS.chips.forEach((color, index) => fill(context, color, 100 + index * 16, 26, 12, 8));
  for (const x of [64, 120, 176]) {
    fill(context, COLORS.cardOutline, x, 88, 20, 2);
    fill(context, COLORS.cardOutline, x, 112, 20, 2);
    fill(context, COLORS.cardOutline, x, 90, 2, 22);
    fill(context, COLORS.cardOutline, x + 18, 90, 2, 22);
  }
}

/** A stool at the origin (28 × 18) with its gold seat edge. */
export function paintStool(context: Painter): void {
  fill(context, COLORS.stool, 0, 0, 28, 18);
  fill(context, COLORS.stoolTop, 0, 0, 28, 4);
}
