import Phaser from 'phaser';

import type { Bitmap } from '@/room/art';
import type { Point, Rect, Size } from '@/room/layout';

import { bitmapSize, COLORS, DEALER, FONT, MACHINE, paintBackdrop, paintBitmap, paintStool, paintTable, PLANT } from '@/room/art';
import { coverCrop, fitName, initialOf } from '@/room/avatar';
import { cameraView, inDevicePixels } from '@/room/camera';
import { AVATAR_RADIUS, DEALERS, MACHINES, PLANTS, ROOM, SIGN, START, STOOL_SIZE, STOOLS, TABLE_SIZE, TABLES } from '@/room/layout';

/** What the page can do with the room once it is drawn. */
export interface RoomStage {
  /** Puts the avatar's center here (room pixels). Where the window shows less than the room, the view follows it. */
  setAvatarPosition: (point: Point) => void;
}

export interface RoomSceneOptions {
  name: string;
  /** The member's picture; nothing when it could not be loaded, and a plain circle with the initial stands in. */
  avatar: HTMLImageElement | undefined;
  onReady: (stage: RoomStage) => void;
}

/** The avatar is baked at twice its size, so it stays smooth when the camera zooms in. */
const AVATAR_BAKE = 2;
const AVATAR_EDGE = 1;
const AVATAR_RING = 3;
const AVATAR_INNER = AVATAR_RADIUS - AVATAR_EDGE - AVATAR_RING;

/**
 * Where the board puts the name tag and its arrow, above the avatar's center: the tag is 18 px tall (a 12 px line and
 * 3 px above and below), 6 px wider than its text on each side, and the arrow (12 × 8) sits 4 px above it.
 */
const TAG_TOP = -43;
const TAG_HEIGHT = 18;
const TAG_PADDING = 6;
const TAG_EDGE = 2;
const TAG_BASELINE = -30;
const TAG_TEXT_MAX = 140;
const ARROW: Size = { height: 8, width: 12 };
const ARROW_TOP = -55;

/** Above everything else, so a tag is never hidden behind the furniture its avatar stands near. */
const TAG_DEPTH = ROOM.height + 100;

const SIGN_BASELINE = 83;
const TABLE_LABEL_BASELINE = 66;

const FONT_BOLD = `bold 12px ${FONT.stack}`;

const colorNumber = (css: string): number => Phaser.Display.Color.HexStringToColor(css).color;

/** The text's baseline lands on `baseline` and its middle on `center`, in whole pixels, whatever the font's accents add above it. */
function seat(text: Phaser.GameObjects.Text, center: number, baseline: number): void {
  text.setPosition(Math.round(center - (text.width + text.letterSpacing) / 2), baseline - Math.round(text.getTextMetrics().ascent));
}

/** The tag's text as one line, however the name was typed. */
function singleLine(name: string): string {
  return name.replaceAll(/\s+/g, ' ').trim() || '?';
}

/** How wide a text is in the tag's font, measured on a canvas of its own so no text object has to be built to try it. */
function tagTextWidth(text: string): number {
  const context = document.createElement('canvas').getContext('2d');
  if (!context)
    return 0;
  context.font = FONT_BOLD;
  return context.measureText(text).width;
}

/** The member's picture in a gold ring, or a plain disc with the initial where there is no picture. */
function paintAvatar(context: CanvasRenderingContext2D, picture: HTMLImageElement | undefined, initial: string): void {
  const center = AVATAR_RADIUS * AVATAR_BAKE;
  const disc = (radius: number, color: string): void => {
    context.fillStyle = color;
    context.beginPath();
    context.arc(center, center, radius * AVATAR_BAKE, 0, Math.PI * 2);
    context.fill();
  };
  disc(AVATAR_RADIUS, COLORS.avatarEdge);
  disc(AVATAR_RADIUS - AVATAR_EDGE, COLORS.avatarRing);
  disc(AVATAR_INNER, COLORS.avatarFill);

  if (picture && picture.naturalWidth > 0 && picture.naturalHeight > 0) {
    const crop = coverCrop(picture.naturalWidth, picture.naturalHeight);
    const inner = AVATAR_INNER * AVATAR_BAKE;
    context.save();
    context.beginPath();
    context.arc(center, center, inner, 0, Math.PI * 2);
    context.clip();
    context.imageSmoothingQuality = 'high';
    context.drawImage(picture, crop.x, crop.y, crop.size, crop.size, center - inner, center - inner, 2 * inner, 2 * inner);
    context.restore();
    return;
  }

  context.fillStyle = COLORS.avatarInitial;
  context.font = `bold ${22 * AVATAR_BAKE}px ${FONT.stack}`;
  context.textAlign = 'center';
  context.textBaseline = 'alphabetic';
  // Centered on the ink of this letter, an emoji or a CJK character as well as a capital, not on the font's line.
  const ink = context.measureText(initial);
  context.fillText(initial, center, center + (ink.actualBoundingBoxAscent - ink.actualBoundingBoxDescent) / 2);
}

function bake(textures: Phaser.Textures.TextureManager, key: string, size: Size, filter: Phaser.Textures.FilterMode, paint: (context: CanvasRenderingContext2D) => void): void {
  const canvas = textures.createCanvas(key, size.width, size.height)!;
  paint(canvas.getContext());
  canvas.refresh();
  // After `refresh`, which gives the texture back the game's default filter.
  canvas.setFilter(filter);
}

/**
 * The room, seen from above: wall, floor, furniture, and the member's avatar with its name tag. It draws what it is told
 * and decides nothing; walking and the games come from the page's controller.
 */
export class RoomScene extends Phaser.Scene implements RoomStage {
  private avatarAt: Point = { ...START };
  private figure!: Phaser.GameObjects.Image;
  private readonly options: RoomSceneOptions;
  private resolution = 1;
  private tag!: Phaser.GameObjects.Container;
  private readonly texts: Phaser.GameObjects.Text[] = [];

  constructor(options: RoomSceneOptions) {
    super('room');
    this.options = options;
  }

  create(): void {
    this.cameras.main.setOrigin(0, 0);
    this.bakeTextures();
    this.drawRoom();
    this.createAvatar();
    this.setAvatarPosition(START);

    const onResize = (): void => this.applyView();
    this.scale.on(Phaser.Scale.Events.RESIZE, onResize);
    this.events.once(Phaser.Scenes.Events.SHUTDOWN, () => this.scale.off(Phaser.Scale.Events.RESIZE, onResize));
    this.options.onReady(this);
  }

  setAvatarPosition(point: Point): void {
    this.avatarAt = { x: Math.round(point.x), y: Math.round(point.y) };
    // Drawn in front of what is behind its feet, and behind what is in front of them.
    this.figure.setPosition(this.avatarAt.x, this.avatarAt.y).setDepth(this.avatarAt.y + AVATAR_RADIUS);
    this.tag.setPosition(this.avatarAt.x, this.avatarAt.y);
    this.applyView();
  }

  /**
   * The window's size and the avatar decide what part of the room shows, and how large (`cameraView`, in CSS pixels). The
   * canvas has more pixels than that where the screen does (`stageSize.ts`): its display size is the CSS one.
   */
  private applyView(): void {
    const { displaySize, width } = this.scale;
    const ratio = displaySize.width > 0 ? width / displaySize.width : 1;
    const view = inDevicePixels(cameraView({ height: displaySize.height, width: displaySize.width }, ROOM, this.avatarAt), ratio);
    this.cameras.main.setZoom(view.scale).setScroll(-view.offsetX / view.scale, -view.offsetY / view.scale);

    // A text drawn once at the size of the window it was first seen in would blur when the camera zooms in on it.
    const resolution = Math.ceil(view.scale);
    if (resolution !== this.resolution) {
      this.resolution = resolution;
      for (const text of this.texts)
        text.setResolution(resolution);
    }
  }

  private bakeTextures(): void {
    const { FilterMode } = Phaser.Textures;
    const { avatar, name } = this.options;
    const sharp = (key: string, size: Size, paint: (context: CanvasRenderingContext2D) => void): void =>
      bake(this.textures, key, size, FilterMode.NEAREST, paint);
    const bitmap = (key: string, source: Bitmap): void => sharp(key, bitmapSize(source), context => paintBitmap(context, source));

    sharp('backdrop', ROOM, paintBackdrop);
    sharp('table', TABLE_SIZE, paintTable);
    sharp('stool', STOOL_SIZE, paintStool);
    bitmap('machine', MACHINE);
    bitmap('plant', PLANT);
    bitmap('dealer', DEALER);

    const diameter = 2 * AVATAR_RADIUS * AVATAR_BAKE;
    bake(this.textures, 'avatar', { height: diameter, width: diameter }, FilterMode.LINEAR, context => paintAvatar(context, avatar, initialOf(name)));
    bake(this.textures, 'arrow', ARROW, FilterMode.LINEAR, (context) => {
      context.fillStyle = COLORS.tagArrow;
      context.beginPath();
      context.moveTo(0, 0);
      context.lineTo(ARROW.width, 0);
      context.lineTo(ARROW.width / 2, ARROW.height);
      context.closePath();
      context.fill();
    });
  }

  private drawRoom(): void {
    this.add.image(0, 0, 'backdrop').setOrigin(0, 0);
    this.write('UDC CASINO', { bold: true, color: COLORS.signText, letterSpacing: 6, size: 34 }, SIGN.x + SIGN.width / 2, SIGN_BASELINE).setDepth(1);

    // Drawn by their bottom edge, so whatever stands lower in the room is in front.
    const place = (pieces: readonly Rect[], key: string): void => {
      for (const piece of pieces)
        this.add.image(piece.x, piece.y, key).setOrigin(0, 0).setDepth(piece.y + piece.height);
    };
    place(MACHINES, 'machine');
    place(DEALERS, 'dealer');
    place(TABLES, 'table');
    place(STOOLS, 'stool');
    place(PLANTS, 'plant');

    for (const table of TABLES)
      this.write('BLACKJACK', { color: COLORS.label, letterSpacing: 3, size: 14 }, table.x + table.width / 2, table.y + TABLE_LABEL_BASELINE).setDepth(table.y + table.height + 0.1);
  }

  private createAvatar(): void {
    this.figure = this.add.image(0, 0, 'avatar').setDisplaySize(2 * AVATAR_RADIUS, 2 * AVATAR_RADIUS);

    const text = this.write(fitName(singleLine(this.options.name), shown => tagTextWidth(shown) <= TAG_TEXT_MAX), { bold: true, color: COLORS.tagText, size: 12 }, 0, TAG_BASELINE);
    const width = 2 * Math.ceil(text.width / 2) + 2 * TAG_PADDING;
    const box = this.add.graphics();
    box.fillStyle(colorNumber(COLORS.tagFill));
    // A box and the same box taller and wider by the frame, which leaves the corners out like the board's frame does.
    box.fillRect(-width / 2 - TAG_EDGE, TAG_TOP, width + 2 * TAG_EDGE, TAG_HEIGHT);
    box.fillRect(-width / 2, TAG_TOP - TAG_EDGE, width, TAG_HEIGHT + 2 * TAG_EDGE);
    const arrow = this.add.image(0, ARROW_TOP, 'arrow').setOrigin(0.5, 0);

    this.tag = this.add.container(0, 0, [box, arrow, text]).setDepth(TAG_DEPTH);
  }

  /** Text made like the board's: a pixel font with its letter spacing, centered on `center` with its baseline on `baseline`. */
  private write(label: string, style: { bold?: boolean; color: string; letterSpacing?: number; size: number }, center: number, baseline: number): Phaser.GameObjects.Text {
    const text = this.add.text(0, 0, label, {
      color: style.color,
      fontFamily: FONT.stack,
      fontSize: `${style.size}px`,
      fontStyle: style.bold ? 'bold' : '',
      letterSpacing: style.letterSpacing ?? 0,
    });
    seat(text, center, baseline);
    this.texts.push(text);
    return text;
  }
}
