import type { Point, Size } from '@/room/layout';

/** Where the room sits in its area: a point of the room lands on the screen at `world * scale + offset`. */
export interface CameraView {
  offsetX: number;
  offsetY: number;
  scale: number;
}

/**
 * What the member sees of the room, as a function of the area it is drawn in and of the avatar.
 *
 * An area at least as large as the room on both axes shows the whole room, scaled up evenly to fit and centered. Any
 * smaller area shows the room at its own size and, per axis, either follows the avatar (the axis the area is too small
 * for, clamped so the room's edge never leaves the area) or centers the room (the axis it is large enough for).
 */
export function cameraView(area: Size, room: Size, focus: Point): CameraView {
  if (area.width >= room.width && area.height >= room.height) {
    const scale = Math.min(area.width / room.width, area.height / room.height);
    return { offsetX: (area.width - room.width * scale) / 2, offsetY: (area.height - room.height * scale) / 2, scale };
  }
  return { offsetX: axisOffset(area.width, room.width, focus.x), offsetY: axisOffset(area.height, room.height, focus.y), scale: 1 };
}

/**
 * The same view for a canvas that has `ratio` device pixels to a CSS pixel (a phone, a laptop at 150 %), in device pixels.
 * The offsets are whole pixels, so the room's edges and its squares stay sharp where the area leaves a fraction over.
 */
export function inDevicePixels(view: CameraView, ratio: number): CameraView {
  return { offsetX: Math.round(view.offsetX * ratio), offsetY: Math.round(view.offsetY * ratio), scale: view.scale * ratio };
}

function axisOffset(area: number, room: number, focus: number): number {
  if (area >= room)
    return (area - room) / 2;
  return Math.min(0, Math.max(area - room, area / 2 - focus));
}
