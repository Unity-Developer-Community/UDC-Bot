import { describe, expect, it } from 'vitest';

import type { Point, Rect } from '@/room/layout';

import { AVATAR_RADIUS, DEALERS, FLOOR_TOP, MACHINES, PLANTS, ROOM, RUNNER, SOLIDS, SPOTS, START, TABLES } from '@/room/layout';

const CELL = 4;
const COLUMNS = ROOM.width / CELL;
const ROWS = ROOM.height / CELL;

/** Whether the avatar's circle, centered here, would overlap a solid (each solid grown by the radius on every side). */
function blockedAt(point: Point): boolean {
  return SOLIDS.some(solid =>
    point.x > solid.x - AVATAR_RADIUS && point.x < solid.x + solid.width + AVATAR_RADIUS
    && point.y > solid.y - AVATAR_RADIUS && point.y < solid.y + solid.height + AVATAR_RADIUS);
}

/** The cells the avatar's center can walk to from `from`, found cell by cell; the real path search replaces this later. */
function reachableCells(from: Point): Uint8Array {
  const seen = new Uint8Array(COLUMNS * ROWS);
  const center = (cell: number): number => cell * CELL + CELL / 2;
  const open = (column: number, row: number): boolean =>
    column >= 0 && column < COLUMNS && row >= 0 && row < ROWS && seen[row * COLUMNS + column] === 0 && !blockedAt({ x: center(column), y: center(row) });
  const first = [Math.floor(from.x / CELL), Math.floor(from.y / CELL)] as const;
  const queue = [first];
  seen[first[1] * COLUMNS + first[0]] = 1;
  while (queue.length > 0) {
    const [column, row] = queue.pop()!;
    for (const [dx, dy] of [[1, 0], [-1, 0], [0, 1], [0, -1]] as const) {
      if (open(column + dx, row + dy)) {
        seen[(row + dy) * COLUMNS + column + dx] = 1;
        queue.push([column + dx, row + dy] as const);
      }
    }
  }
  return seen;
}

const inside = (rect: Rect): boolean => rect.x >= 0 && rect.y >= 0 && rect.x + rect.width <= ROOM.width && rect.y + rect.height <= ROOM.height;
const distance = (a: Point, b: Point): number => Math.hypot(a.x - b.x, a.y - b.y);

describe('room layout', () => {
  it('has eight machines, two tables with a dealer each, and four plants', () => {
    expect(MACHINES).toHaveLength(8);
    expect(TABLES).toHaveLength(2);
    expect(DEALERS).toHaveLength(2);
    expect(PLANTS).toHaveLength(4);
  });

  it('keeps every piece inside the room', () => {
    for (const piece of [...MACHINES, ...TABLES, ...DEALERS, ...PLANTS, RUNNER, ...SPOTS.map(spot => spot.highlight)])
      expect(inside(piece), JSON.stringify(piece)).toBe(true);
  });

  it('offers a spot for each machine and each table, with the words of its prompt', () => {
    const slots = SPOTS.filter(spot => spot.kind === 'slots');
    const tables = SPOTS.filter(spot => spot.kind === 'blackjack');

    expect(slots).toHaveLength(8);
    expect(tables).toHaveLength(2);
    expect(slots.map(spot => spot.prompt)).toEqual(Array.from({ length: 8 }).fill('Play slots'));
    expect(tables.map(spot => spot.prompt)).toEqual(['Sit at blackjack', 'Sit at blackjack']);
    expect(new Set(SPOTS.map(spot => spot.id)).size).toBe(10);
  });

  it('frames the picture of each spot evenly: 6 px around a machine, 10 px around a table', () => {
    const pictures = [...MACHINES, ...TABLES];

    SPOTS.forEach((spot, index) => {
      const picture = pictures[index]!;
      const margin = spot.kind === 'slots' ? 6 : 10;
      expect(spot.highlight, spot.id).toEqual({ height: picture.height + 2 * margin, width: picture.width + 2 * margin, x: picture.x - margin, y: picture.y - margin });
    });
  });

  it('starts the avatar on the carpet runner, on the floor and clear of every solid', () => {
    expect(START.x).toBe(RUNNER.x + RUNNER.width / 2);
    expect(START.y - AVATAR_RADIUS).toBeGreaterThanOrEqual(FLOOR_TOP);
    expect(blockedAt(START)).toBe(false);
  });

  it('keeps the avatar inside the room: it stops at the side walls, the bottom and the wall band', () => {
    expect(blockedAt({ x: AVATAR_RADIUS - 1, y: 400 })).toBe(true);
    expect(blockedAt({ x: AVATAR_RADIUS + 1, y: 400 })).toBe(false);
    expect(blockedAt({ x: ROOM.width - AVATAR_RADIUS + 1, y: 400 })).toBe(true);
    expect(blockedAt({ x: ROOM.width - AVATAR_RADIUS - 1, y: 400 })).toBe(false);
    expect(blockedAt({ x: 640, y: ROOM.height - AVATAR_RADIUS + 1 })).toBe(true);
    expect(blockedAt({ x: 640, y: ROOM.height - AVATAR_RADIUS - 1 })).toBe(false);
    expect(blockedAt({ x: 640, y: FLOOR_TOP + AVATAR_RADIUS - 1 })).toBe(true);
  });

  it('keeps every standing place free, reachable from the start, and out of reach at the start', () => {
    const reachable = reachableCells(START);

    for (const spot of SPOTS) {
      expect(blockedAt(spot.stand), `${spot.id} is free`).toBe(false);
      expect(reachable[Math.floor(spot.stand.y / CELL) * COLUMNS + Math.floor(spot.stand.x / CELL)], `${spot.id} is reachable`).toBe(1);
      expect(distance(START, spot.stand), `${spot.id} is not in reach at the start`).toBeGreaterThan(spot.reach);
    }
  });

  it('lets the avatar touch the front of a machine and still be within its reach', () => {
    for (const spot of SPOTS.filter(spot => spot.kind === 'slots')) {
      const machine = MACHINES[SPOTS.indexOf(spot)]!;
      const touching = { x: spot.stand.x, y: machine.y + machine.height + AVATAR_RADIUS };

      expect(blockedAt({ x: touching.x, y: touching.y + 1 }), `${spot.id} can be touched`).toBe(false);
      expect(distance(touching, spot.stand), spot.id).toBeLessThanOrEqual(spot.reach);
    }
  });

  it('reaches all three stools of a table from its standing place', () => {
    for (const spot of SPOTS.filter(spot => spot.kind === 'blackjack')) {
      const table = TABLES[SPOTS.indexOf(spot) - MACHINES.length]!;
      for (const x of [43, 130, 217])
        expect(distance({ x: table.x + x, y: table.y + table.height + AVATAR_RADIUS + 1 }, spot.stand), spot.id).toBeLessThanOrEqual(spot.reach);
    }
  });
});
