import { MAP } from '../sim/map';
import { stepMotion, type MotionState } from '../sim/motion';
import type { OwnState } from '../net/protocol';

interface Pending { seq: number; moveX: number; moveY: number }

/**
 * Client-side prediction of the player's own ship, with server reconciliation.
 * - prediction on: every input moves the ship immediately with the same code the server runs.
 * - reconciliation on: each snapshot resets the ship to the server's state for the last
 *   acknowledged input and replays the inputs the server has not seen yet.
 * - reconciliation off: the snapshot state is taken as is (no replay), so the ship is pulled
 *   back by a round trip's worth of movement on every snapshot.
 */
export class Predictor {
  state: MotionState | null = null;
  private pending: Pending[] = [];
  /** Visual offset left by a correction, decayed over ~100 ms so small fixes do not pop. */
  smoothX = 0;
  smoothY = 0;
  /** Size of the last correction in world units, and how many non-zero corrections so far. */
  lastError = 0;
  corrections = 0;
  replayed = 0;

  get unacked(): number { return this.pending.length; }

  reset() {
    this.state = null;
    this.pending = [];
    this.smoothX = this.smoothY = 0;
  }

  /** Called once per client tick with the input just sent. */
  applyInput(seq: number, moveX: number, moveY: number, canMove: boolean) {
    this.pending.push({ seq, moveX, moveY });
    if (this.pending.length > 120) this.pending.shift();
    if (canMove && this.state) stepMotion(this.state, moveX, moveY, MAP);
  }

  onSnapshot(own: OwnState, ackSeq: number, reconcile: boolean, canMove: boolean) {
    while (this.pending.length && this.pending[0]!.seq <= ackSeq) this.pending.shift();
    const server: MotionState = { x: own.x / 16, y: own.y / 16, vx: own.vx / 16, vy: own.vy / 16, boostTicks: own.boostTicks };
    if (!this.state || !canMove) {
      this.state = server;
      this.smoothX = this.smoothY = 0;
      return;
    }

    const beforeX = this.state.x;
    const beforeY = this.state.y;
    this.state = server;
    if (reconcile) {
      for (const p of this.pending) stepMotion(this.state, p.moveX, p.moveY, MAP);
      this.replayed = this.pending.length;
    } else {
      this.replayed = 0;
    }

    const ex = beforeX - this.state.x;
    const ey = beforeY - this.state.y;
    this.lastError = Math.hypot(ex, ey);
    if (this.lastError > 0) this.corrections++;
    if (reconcile && this.lastError < 48) {
      this.smoothX += ex;
      this.smoothY += ey;
    } else {
      this.smoothX = this.smoothY = 0; // big jumps (respawn, teleport) or the no-reconciliation demo: show them raw
    }
  }

  decay(dtSeconds: number) {
    const k = Math.exp(-dtSeconds * 15);
    this.smoothX *= k;
    this.smoothY *= k;
  }
}
