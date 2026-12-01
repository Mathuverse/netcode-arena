import type { EntityState, Snapshot } from '../net/protocol';
import { TICK_RATE } from '../sim/constants';

const TICK_MS = 1000 / TICK_RATE;

export interface InterpolatedEntity { x: number; y: number; aim: number; e: EntityState }

/**
 * Entity interpolation: other ships are drawn `delayMs` in the past, between the two snapshots
 * around that moment, so they move smoothly even when snapshots arrive late, bunched or not at all.
 */
export class Interpolator {
  private buf: Snapshot[] = [];
  private offsetMs: number | null = null; // server time minus client time, smoothed
  starved = 0; // frames where render time ran past the newest snapshot

  reset() {
    this.buf = [];
    this.offsetMs = null;
  }

  push(s: Snapshot, now: number) {
    this.buf.push(s);
    if (this.buf.length > 60) this.buf.shift();
    const target = s.tick * TICK_MS - now;
    if (this.offsetMs === null || Math.abs(target - this.offsetMs) > 250) this.offsetMs = target;
    else this.offsetMs += (target - this.offsetMs) * 0.05;
  }

  /** Server tick (fractional) to draw at. */
  renderTick(now: number, delayMs: number): number {
    if (this.offsetMs === null) return 0;
    return (now + this.offsetMs - delayMs) / TICK_MS;
  }

  sample(renderTick: number): Map<number, InterpolatedEntity> {
    const out = new Map<number, InterpolatedEntity>();
    const buf = this.buf;
    if (buf.length === 0) return out;

    let i = buf.length - 1;
    while (i > 0 && buf[i]!.tick > renderTick) i--;
    const a = buf[i]!;
    const b = buf[i + 1];
    if (!b) {
      if (renderTick > a.tick) this.starved++;
      a.entities.forEach((e, slot) => { if (e) out.set(slot, { x: e.x / 16, y: e.y / 16, aim: toRad(e.aim), e }); });
      return out;
    }

    const t = Math.min(1, Math.max(0, (renderTick - a.tick) / (b.tick - a.tick)));
    b.entities.forEach((eb, slot) => {
      if (!eb) return;
      const ea = a.entities[slot];
      // Not in the older snapshot, or respawned (teleport): no lerp.
      if (!ea || !(ea.flags & 1) || Math.abs(ea.x - eb.x) + Math.abs(ea.y - eb.y) > 64 * 16) {
        out.set(slot, { x: eb.x / 16, y: eb.y / 16, aim: toRad(eb.aim), e: t < 0.5 && ea ? ea : eb });
        return;
      }
      out.set(slot, {
        x: (ea.x + (eb.x - ea.x) * t) / 16,
        y: (ea.y + (eb.y - ea.y) * t) / 16,
        aim: lerpAngle(toRad(ea.aim), toRad(eb.aim), t),
        e: t < 0.5 ? ea : eb,
      });
    });
    return out;
  }
}

export const toRad = (aimByte: number) => (aimByte / 256) * Math.PI * 2;

export function lerpAngle(a: number, b: number, t: number): number {
  let d = b - a;
  while (d > Math.PI) d -= Math.PI * 2;
  while (d < -Math.PI) d += Math.PI * 2;
  return a + d * t;
}
