/**
 * The room as data, in room pixels (1280 × 720; the camera scales it to the window). Every number is read from the board
 * `Room concept` (canvas page `Web casino #411`, component `CasinoRoom`), so a change of look starts there.
 */

export interface Point {
  x: number;
  y: number;
}

export interface Size {
  height: number;
  width: number;
}

export interface Rect {
  height: number;
  width: number;
  x: number;
  y: number;
}

export type SpotKind = 'blackjack' | 'slots';

/** Where the member plays: a machine or a table, and the place the avatar stands to use it. */
export interface Spot {
  id: string;
  /** The box the highlight frames: the picture grown by a few pixels, as in the board. */
  highlight: Rect;
  kind: SpotKind;
  /** The words of the prompt button. */
  prompt: string;
  /** How far the avatar's center may be from `stand` for the spot to be in reach. */
  reach: number;
  /** The avatar's center where the board draws it next to the spot: under the machine, on the seat side of the table. */
  stand: Point;
}

export const ROOM: Size = { height: 720, width: 1280 };

/** The wall (with its trim) ends here and the floor starts. */
export const FLOOR_TOP = 162;

/**
 * The avatar is a circle about as tall as the board's pixel figure (42 px). A starting value, judged in play.
 */
export const AVATAR_RADIUS = 21;

/** On the carpet runner, where the board draws the avatar when it is near nothing: its feet at y = 652. */
export const START: Point = { x: 640, y: 631 };

export const RUNNER: Rect = { height: ROOM.height - FLOOR_TOP, width: 128, x: 576, y: FLOOR_TOP };

export const SIGN: Rect = { height: 64, width: 340, x: 470, y: 40 };

const MACHINE_SIZE: Size = { height: 88, width: 56 };
export const TABLE_SIZE: Size = { height: 140, width: 260 };
const DEALER_SIZE: Size = { height: 42, width: 30 };
export const STOOL_SIZE: Size = { height: 18, width: 28 };
const PLANT_SIZE: Size = { height: 40, width: 32 };

export const MACHINES: readonly Rect[] = [96, 176, 256, 336, 888, 968, 1048, 1128].map(x => ({ ...MACHINE_SIZE, x, y: 104 }));

export const TABLES: readonly Rect[] = [300, 720].map(x => ({ ...TABLE_SIZE, x, y: 360 }));

/** Each table has its dealer standing behind it: furniture, not another player. */
export const DEALERS: readonly Rect[] = TABLES.map(table => ({ ...DEALER_SIZE, x: table.x + 115, y: table.y - 34 }));

/** Three stools on the seat side of each table. The avatar walks over them: they are not solid. */
export const STOOLS: readonly Rect[] = TABLES.flatMap(table => [29, 116, 203].map(x => ({ ...STOOL_SIZE, x: table.x + x, y: table.y + 152 })));

export const PLANTS: readonly Rect[] = [
  { x: 24, y: 172 },
  { x: 1224, y: 172 },
  { x: 24, y: 664 },
  { x: 1224, y: 664 },
].map(position => ({ ...PLANT_SIZE, ...position }));

/** The edge slabs sit just outside the room, so that a circle against rectangles is the only rule walking needs. */
const EDGE = 64;

/** What the avatar's circle cannot overlap: the wall, the furniture and, outside the room, its edge. */
export const SOLIDS: readonly Rect[] = [
  { height: FLOOR_TOP, width: ROOM.width, x: 0, y: 0 },
  ...MACHINES,
  ...TABLES,
  ...DEALERS,
  ...PLANTS,
  { height: ROOM.height, width: EDGE, x: -EDGE, y: 0 },
  { height: ROOM.height, width: EDGE, x: ROOM.width, y: 0 },
  { height: EDGE, width: ROOM.width, x: 0, y: ROOM.height },
];

function grow(rect: Rect, by: number): Rect {
  return { height: rect.height + 2 * by, width: rect.width + 2 * by, x: rect.x - by, y: rect.y - by };
}

/**
 * Under a machine the board stands the avatar 47 px below it; a machine is in reach from there and from where the avatar
 * touches its front (46 px away). A table is wider, so its reach covers the three stools.
 */
const SLOT_STAND_Y = 259;
const SLOT_REACH = 48;
const TABLE_STAND_Y = 577;
const TABLE_REACH = 110;

export const SPOTS: readonly Spot[] = [
  ...MACHINES.map((machine, index): Spot => ({
    highlight: grow(machine, 6),
    id: `slots-${index + 1}`,
    kind: 'slots',
    prompt: 'Play slots',
    reach: SLOT_REACH,
    stand: { x: machine.x + machine.width / 2, y: SLOT_STAND_Y },
  })),
  ...TABLES.map((table, index): Spot => ({
    highlight: grow(table, 10),
    id: `blackjack-${index + 1}`,
    kind: 'blackjack',
    prompt: 'Sit at blackjack',
    reach: TABLE_REACH,
    stand: { x: table.x + table.width / 2, y: TABLE_STAND_Y },
  })),
];
