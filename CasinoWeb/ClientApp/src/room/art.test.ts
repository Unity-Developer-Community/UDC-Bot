import { describe, expect, it } from 'vitest';

import type { Painter } from '@/room/art';

import { bitmapSize, COLORS, DEALER, MACHINE, paintBackdrop, paintBitmap, PLANT } from '@/room/art';
import { FLOOR_TOP, MACHINES, PLANTS, ROOM, RUNNER } from '@/room/layout';

interface Fill {
  color: string;
  height: number;
  width: number;
  x: number;
  y: number;
}

/** A context that writes down what is painted instead of painting it. */
function recorder(): { fills: Fill[]; painter: Painter } {
  const fills: Fill[] = [];
  let color = '';
  const painter = {
    get fillStyle(): string {
      return color;
    },
    set fillStyle(value: string) {
      color = value;
    },
    fillRect: (x: number, y: number, width: number, height: number): void => {
      fills.push({ color, height, width, x, y });
    },
  };
  return { fills, painter };
}

describe('bitmaps', () => {
  it.each([['machine', MACHINE], ['plant', PLANT], ['dealer', DEALER]] as const)('%s is a rectangle of known pixels', (_name, bitmap) => {
    const [first] = bitmap.rows;
    for (const row of bitmap.rows) {
      expect(row).toHaveLength(first!.length);
      for (const character of row)
        expect(character === '.' || character in bitmap.palette, `"${character}"`).toBe(true);
    }
  });

  it('are as large as the furniture the layout makes room for', () => {
    expect(bitmapSize(MACHINE)).toEqual({ height: MACHINES[0]!.height, width: MACHINES[0]!.width });
    expect(bitmapSize(PLANT)).toEqual({ height: PLANTS[0]!.height, width: PLANTS[0]!.width });
    expect(bitmapSize(DEALER)).toEqual({ height: 42, width: 30 });
  });

  it('paints one block per pixel that is not transparent, at its size', () => {
    const { fills, painter } = recorder();

    paintBitmap(painter, { palette: { a: '#111111', b: '#222222' }, pixel: 3, rows: ['a.', '.b'] });

    expect(fills).toEqual([
      { color: '#111111', height: 3, width: 3, x: 0, y: 0 },
      { color: '#222222', height: 3, width: 3, x: 3, y: 3 },
    ]);
  });
});

describe('backdrop', () => {
  it('lays the floor in alternating squares, dark in the corner, down to the room\'s bottom edge', () => {
    const { fills, painter } = recorder();

    paintBackdrop(painter);
    const floor = fills.filter(fill => (fill.color === COLORS.floorDark || fill.color === COLORS.floorLight) && fill.height <= 32);

    expect(floor[0]).toEqual({ color: COLORS.floorDark, height: 32, width: 32, x: 0, y: FLOOR_TOP });
    expect(floor[1]).toEqual({ color: COLORS.floorLight, height: 32, width: 32, x: 32, y: FLOOR_TOP });
    expect(floor).toHaveLength(Math.ceil(ROOM.width / 32) * Math.ceil((ROOM.height - FLOOR_TOP) / 32));
    expect(Math.max(...floor.map(fill => fill.y + fill.height))).toBe(ROOM.height);
  });

  it('puts a gold edge on both sides of the carpet runner and stripes across it', () => {
    const { fills, painter } = recorder();

    paintBackdrop(painter);
    const edges = fills.filter(fill => fill.color === COLORS.runnerEdge && fill.y === RUNNER.y && fill.height === RUNNER.height);
    const stripes = fills.filter(fill => fill.color === COLORS.runnerStripe);

    expect(edges.map(fill => fill.x)).toEqual([RUNNER.x, RUNNER.x + RUNNER.width - 4]);
    expect(stripes.every(fill => fill.x === RUNNER.x && fill.width === RUNNER.width && fill.height === 4)).toBe(true);
    expect(stripes.map(fill => fill.y).slice(0, 3)).toEqual([RUNNER.y, RUNNER.y + 32, RUNNER.y + 64]);
  });

  it('keeps the wall, its trim and the floor from overlapping', () => {
    const { fills, painter } = recorder();

    paintBackdrop(painter);
    const wall = fills.find(fill => fill.color === COLORS.wall)!;
    const trim = fills.find(fill => fill.color === COLORS.trim && fill.height === 8 && fill.width === ROOM.width)!;
    const shadow = fills.find(fill => fill.color === COLORS.trimShadow)!;

    expect(wall.y + wall.height).toBe(trim.y);
    expect(trim.y + trim.height).toBe(shadow.y);
    expect(shadow.y + shadow.height).toBe(FLOOR_TOP);
  });
});
