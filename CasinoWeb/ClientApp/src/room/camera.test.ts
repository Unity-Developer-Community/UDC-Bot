import { describe, expect, it } from 'vitest';

import { cameraView, inDevicePixels } from '@/room/camera';
import { AVATAR_RADIUS, ROOM, START } from '@/room/layout';

const view = (width: number, height: number, focus = START): ReturnType<typeof cameraView> => cameraView({ height, width }, ROOM, focus);

describe('camera view', () => {
  it('shows the whole room scaled up to fit when the area is larger on both sides', () => {
    expect(view(1920, 1080)).toEqual({ offsetX: 0, offsetY: 0, scale: 1.5 });
  });

  it('shows the room as it is, with no offset, in an area of exactly its size', () => {
    expect(view(1280, 720)).toEqual({ offsetX: 0, offsetY: 0, scale: 1 });
  });

  it('scales an area of another shape evenly and centers the room in it', () => {
    expect(view(1600, 1000)).toEqual({ offsetX: 0, offsetY: 50, scale: 1.25 });
    expect(view(2560, 1080)).toEqual({ offsetX: 320, offsetY: 0, scale: 1.5 });
  });

  it('centers the room on the wide axis and follows the avatar on the short one (1366 × 650)', () => {
    expect(view(1366, 650)).toEqual({ offsetX: 43, offsetY: -70, scale: 1 });
    expect(view(1366, 650, { x: 640, y: 360 })).toEqual({ offsetX: 43, offsetY: -35, scale: 1 });
    expect(view(1366, 650, { x: 640, y: 200 }).offsetY).toBe(0);
  });

  it('follows the avatar on the narrow axis and centers the room on the tall one (390 × 844)', () => {
    expect(view(390, 844)).toEqual({ offsetX: -445, offsetY: 62, scale: 1 });
    expect(view(390, 844, { x: AVATAR_RADIUS, y: 400 }).offsetX).toBe(0);
    expect(view(390, 844, { x: ROOM.width - AVATAR_RADIUS, y: 400 }).offsetX).toBe(390 - ROOM.width);
  });

  it('follows the avatar on both axes, clamped at the room\'s edge, when the area is smaller on both (844 × 390)', () => {
    expect(view(844, 390)).toEqual({ offsetX: -218, offsetY: -330, scale: 1 });
    expect(view(844, 390, { x: AVATAR_RADIUS, y: 150 })).toEqual({ offsetX: 0, offsetY: 0, scale: 1 });
    expect(view(844, 390, { x: ROOM.width - AVATAR_RADIUS, y: ROOM.height - AVATAR_RADIUS })).toEqual({ offsetX: 844 - ROOM.width, offsetY: 390 - ROOM.height, scale: 1 });
  });

  it('keeps the scale at 1 as soon as either side is smaller than the room', () => {
    expect(view(5000, 719).scale).toBe(1);
    expect(view(1279, 5000).scale).toBe(1);
  });

  it('never lets the room\'s edge into the area on an axis that follows, and always keeps the avatar in view', () => {
    for (const [width, height] of [[390, 844], [844, 390], [1000, 600], [1366, 650], [1279, 719], [320, 480]] as const) {
      for (const x of [AVATAR_RADIUS, 300, 640, 1000, ROOM.width - AVATAR_RADIUS]) {
        for (const y of [AVATAR_RADIUS, 200, 400, 631, ROOM.height - AVATAR_RADIUS]) {
          const { offsetX, offsetY, scale } = view(width, height, { x, y });
          const label = `${width}x${height} at ${x},${y}`;

          expect(scale, label).toBe(1);
          if (width < ROOM.width)
            expect(offsetX, label).toBeGreaterThanOrEqual(width - ROOM.width);
          if (height < ROOM.height)
            expect(offsetY, label).toBeGreaterThanOrEqual(height - ROOM.height);
          expect(offsetX, label).toBeLessThanOrEqual(Math.max(0, (width - ROOM.width) / 2));
          expect(offsetY, label).toBeLessThanOrEqual(Math.max(0, (height - ROOM.height) / 2));
          expect(x + offsetX, label).toBeGreaterThanOrEqual(0);
          expect(x + offsetX, label).toBeLessThanOrEqual(width);
          expect(y + offsetY, label).toBeGreaterThanOrEqual(0);
          expect(y + offsetY, label).toBeLessThanOrEqual(height);
        }
      }
    }
  });

  it('answers real numbers for an area that has no size yet', () => {
    const { offsetX, offsetY, scale } = view(0, 0);

    expect([offsetX, offsetY, scale].every(Number.isFinite)).toBe(true);
    expect(scale).toBe(1);
  });
});

describe('camera view in device pixels', () => {
  it('is the same view where a CSS pixel is one device pixel', () => {
    expect(inDevicePixels(view(1366, 650), 1)).toEqual(view(1366, 650));
  });

  it('multiplies the scale and the offsets by the pixel ratio', () => {
    expect(inDevicePixels(view(1600, 1000), 2)).toEqual({ offsetX: 0, offsetY: 100, scale: 2.5 });
    expect(inDevicePixels(view(390, 844), 3)).toEqual({ offsetX: -1335, offsetY: 186, scale: 3 });
  });

  it('keeps the offsets whole pixels', () => {
    // The room's 43 px margin at 1.25 device pixels to a CSS pixel is 53.75.
    expect(inDevicePixels(view(1366, 650), 1.25)).toMatchObject({ offsetX: 54, scale: 1.25 });
  });
});
