// Port of src/Arena.Sim/Motion.cs. Same operations in the same order, so the result is
// bit-identical to the server (checked by motion.test.ts against golden vectors).
// Do not reorder arithmetic, use Math.round, or add trigonometry here.
import { ACCEL_PER_TICK, DT, FRICTION, MAX_SPEED, MAX_SPEED_BOOST, QUANTUM, SHIP_RADIUS, STICK_MAX, STOP_SPEED } from './constants';
import type { ArenaMap, Wall } from './map';

export interface MotionState {
  x: number;
  y: number;
  vx: number;
  vy: number;
  boostTicks: number;
}

export const quantize = (v: number): number => Math.floor(v * QUANTUM + 0.5) / QUANTUM;

export function stepMotion(m: MotionState, moveX: number, moveY: number, map: ArenaMap): void {
  let ix = moveX;
  let iy = moveY;
  const len2 = ix * ix + iy * iy;
  if (len2 > STICK_MAX * STICK_MAX) {
    const s = STICK_MAX / Math.sqrt(len2);
    ix = ix * s;
    iy = iy * s;
  }

  let vx = (m.vx + (ix * ACCEL_PER_TICK) / STICK_MAX) * FRICTION;
  let vy = (m.vy + (iy * ACCEL_PER_TICK) / STICK_MAX) * FRICTION;

  const max = m.boostTicks > 0 ? MAX_SPEED_BOOST : MAX_SPEED;
  const sp2 = vx * vx + vy * vy;
  if (sp2 > max * max) {
    const s = max / Math.sqrt(sp2);
    vx = vx * s;
    vy = vy * s;
  } else if (len2 === 0 && sp2 < STOP_SPEED * STOP_SPEED) {
    vx = 0;
    vy = 0;
  }

  const p = { x: m.x + vx * DT, y: m.y + vy * DT, vx, vy };
  for (const w of map.walls) resolveWall(p, w);

  m.x = quantize(p.x);
  m.y = quantize(p.y);
  m.vx = quantize(p.vx);
  m.vy = quantize(p.vy);
  if (m.boostTicks > 0) m.boostTicks--;
}

function resolveWall(p: { x: number; y: number; vx: number; vy: number }, w: Wall): void {
  const r = SHIP_RADIUS;
  const [minX, minY, maxX, maxY] = w;
  const cx = p.x < minX ? minX : p.x > maxX ? maxX : p.x;
  const cy = p.y < minY ? minY : p.y > maxY ? maxY : p.y;
  const dx = p.x - cx;
  const dy = p.y - cy;
  const d2 = dx * dx + dy * dy;
  if (d2 >= r * r) return;

  let nx: number;
  let ny: number;
  if (d2 > 0) {
    const d = Math.sqrt(d2);
    nx = dx / d;
    ny = dy / d;
    const push = r - d;
    p.x = p.x + nx * push;
    p.y = p.y + ny * push;
  } else {
    const left = p.x - minX;
    const right = maxX - p.x;
    const top = p.y - minY;
    const bottom = maxY - p.y;
    const min = Math.min(Math.min(left, right), Math.min(top, bottom));
    if (min === left) { nx = -1; ny = 0; p.x = minX - r; }
    else if (min === right) { nx = 1; ny = 0; p.x = maxX + r; }
    else if (min === top) { nx = 0; ny = -1; p.y = minY - r; }
    else { nx = 0; ny = 1; p.y = maxY + r; }
  }

  const vn = p.vx * nx + p.vy * ny;
  if (vn < 0) {
    p.vx = p.vx - vn * nx;
    p.vy = p.vy - vn * ny;
  }
}
