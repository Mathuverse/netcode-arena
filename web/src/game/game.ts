import { EntityFlags, type Snapshot } from '../net/protocol';
import { DT, FIRE_COOLDOWN_TICKS, SHOT_RANGE } from '../sim/constants';
import { rayWalls } from '../sim/geometry';
import { MAP } from '../sim/map';
import type { Renderer, Scene, ShipView, Ghost } from '../render/renderer';
import type { Hud } from '../ui/hud';
import type { NetcodeSettings, Overlay } from '../ui/overlay';
import { aimVector, type InputState } from './input';
import { Interpolator, toRad } from './interpolation';
import { Predictor } from './prediction';
import type { GameSession } from './session';

export const INTERP_DELAY_MS = 100;

const canMove = (s: Snapshot) => s.phase === 0 && (s.own.flags & EntityFlags.Alive) !== 0;

/** One game in progress: client ticks at 30 Hz, render every frame, all netcode toggles. */
export class Game {
  readonly predictor = new Predictor();
  readonly interp = new Interpolator();
  private acc = 0;
  private lastPump = performance.now();
  private timer = 0;
  private localCooldown = 0;
  private localAim = 0;
  private bytesWindow: { at: number; bytes: number }[] = [];
  private lastRewindMs = 0;
  private lastHitAt = 0;

  constructor(
    readonly session: GameSession,
    private readonly renderer: Renderer,
    private readonly input: InputState,
    private readonly overlay: Overlay,
    private readonly hud: Hud,
  ) {
    session.onSnapshot = (s) => this.onSnapshot(s);
    this.applySettings(overlay.settings);
    // Client ticks run on a timer, not on animation frames, so input keeps flowing at 30 Hz
    // even when the frame rate drops.
    this.timer = window.setInterval(() => this.pump(), 4);
  }

  stop() {
    clearInterval(this.timer);
  }

  private pump() {
    const now = performance.now();
    this.acc = Math.min(this.acc + (now - this.lastPump) / 1000, 0.5);
    this.lastPump = now;
    const snap = this.session.latest;
    if (!snap) return;
    while (this.acc >= DT) {
      this.acc -= DT;
      this.clientTick(snap, now);
    }
  }

  private get settings(): NetcodeSettings { return this.overlay.settings; }
  private get me(): number { return this.session.welcome!.slot; }

  applySettings(s: NetcodeSettings) {
    this.session.net.conditions = { rttMs: s.rttMs, jitterMs: s.jitterMs, lossPct: s.lossPct };
    this.session.setLagCompensation(s.lagCompensation);
    this.session.hideShooter = s.prediction ? this.me : -1;
    if (!s.prediction) this.predictor.reset();
  }

  private onSnapshot(s: Snapshot) {
    const now = performance.now();
    this.interp.push(s, now);
    this.bytesWindow.push({ at: now, bytes: s.bytes });
    for (const sh of s.shots) {
      if (sh.shooter === this.me && sh.target !== 255) { this.lastRewindMs = sh.rewindMs; this.lastHitAt = now; }
    }
    if (this.settings.prediction) this.predictor.onSnapshot(s.own, s.ackSeq, this.settings.reconciliation, canMove(s));
  }

  /** Where the player's own ship is drawn: predicted (plus correction smoothing) or raw server state. */
  private ownPosition(snap: Snapshot): [number, number] {
    const p = this.predictor.state;
    if (this.settings.prediction && p && canMove(snap)) return [p.x + this.predictor.smoothX, p.y + this.predictor.smoothY];
    return [snap.own.x / 16, snap.own.y / 16];
  }

  frame(now: number, dt: number) {
    const snap = this.session.latest;
    if (!snap) return;
    this.pump();
    this.predictor.decay(dt);
    this.renderer.draw(this.buildScene(snap, now));
    this.hud.update(this.session, snap, now);
  }

  private renderTick(snap: Snapshot, now: number): number {
    return this.settings.interpolation ? this.interp.renderTick(now, INTERP_DELAY_MS) : snap.tick;
  }

  private clientTick(snap: Snapshot, now: number) {
    const [mx, my] = this.input.move();
    const [ox, oy] = this.ownPosition(snap);
    const [wx, wy] = this.renderer.screenToWorld(this.input.mouseX, this.input.mouseY, ox, oy);
    const [ax, ay] = aimVector(wx - ox, wy - oy);
    if (ax !== 0 || ay !== 0) this.localAim = Math.atan2(ay, ax);
    const fire = this.input.fire();

    // The tick the player is looking at, for lag compensation.
    const rt = Math.max(0, this.renderTick(snap, now));
    const viewTick = Math.floor(rt);
    const viewFrac = Math.min(255, Math.floor((rt - viewTick) * 256));
    const cmd = this.session.sendInput(mx, my, ax, ay, fire, viewTick, viewFrac);

    const movable = canMove(snap);
    if (this.settings.prediction) {
      this.predictor.applyInput(cmd.seq, mx, my, movable);
      // Cosmetic tracer right away; the server still decides whether it hit.
      if (this.localCooldown > 0) this.localCooldown--;
      if (fire && movable && this.localCooldown === 0 && this.predictor.state) {
        const len = Math.hypot(ax, ay);
        if (len > 0) {
          const dx = ax / len;
          const dy = ay / len;
          const p = this.predictor.state;
          const d = rayWalls(MAP, p.x, p.y, dx, dy, SHOT_RANGE);
          this.session.shots.push({ x0: p.x, y0: p.y, x1: p.x + dx * d, y1: p.y + dy * d, hit: false, shooter: this.me, at: now });
        }
        this.localCooldown = FIRE_COOLDOWN_TICKS;
      }
    }

    const cutoff = now - 1000;
    while (this.bytesWindow.length && this.bytesWindow[0]!.at < cutoff) this.bytesWindow.shift();
    const s = this.settings;
    this.overlay.sample({
      rtt: this.session.rtt,
      tickMs: snap.serverTickMicros / 1000,
      snapBytes: snap.bytes,
      unacked: this.predictor.unacked,
      rows: [
        ['Simulated', `${s.rttMs} ms ± ${s.jitterMs}, ${s.lossPct} % loss`],
        ['Snapshot', `${snap.bytes} B ${snap.baseTick ? `(delta vs ${snap.tick - snap.baseTick} ticks back)` : '(full)'}`],
        ['Snapshots in', `${this.bytesWindow.reduce((a, b) => a + b.bytes, 0)} B/s`],
        ['Last correction', s.prediction ? `${this.predictor.lastError.toFixed(2)} u (replayed ${this.predictor.replayed})` : 'prediction off'],
        ['Corrections', String(this.predictor.corrections)],
        ['Interpolating at', s.interpolation ? `server tick − ${(snap.tick - rt).toFixed(1)}` : 'off'],
        ['Buffer ran dry', `${this.interp.starved} frames`],
        ['Last hit rewound', now - this.lastHitAt < 10_000 ? `${this.lastRewindMs} ms` : '–'],
        ['Lost by fake net', String(this.session.net.dropped)],
      ],
    }, now);
  }

  private buildScene(snap: Snapshot, now: number): Scene {
    const s = this.settings;
    const me = this.me;
    const ships: ShipView[] = [];
    const ghosts: Ghost[] = [];
    const name = (slot: number) => this.session.roster.get(slot)?.name ?? '';

    const others = s.interpolation ? this.interp.sample(this.renderTick(snap, now)) : null;
    snap.entities.forEach((raw, slot) => {
      if (!raw) return;
      if (s.ghosts && raw.flags & EntityFlags.Alive) ghosts.push({ x: raw.x / 16, y: raw.y / 16, color: '#ff3b5c', label: 'server' });
      if (slot === me) return;
      const it = others?.get(slot);
      const e = it?.e ?? raw;
      ships.push({
        slot, x: it ? it.x : raw.x / 16, y: it ? it.y : raw.y / 16, aim: it ? it.aim : toRad(raw.aim),
        hp: e.hp, shield: e.shield, flags: e.flags, name: name(slot), me: false,
      });
    });

    const [ox, oy] = this.ownPosition(snap);
    const own = snap.own;
    ships.push({
      slot: me, x: ox, y: oy,
      aim: s.prediction ? this.localAim : toRad(snap.entities[me]?.aim ?? 0),
      hp: own.hp, shield: own.shield, flags: own.flags, name: name(me), me: true,
    });

    return { camX: ox, camY: oy, ships, pickupMask: snap.pickupMask, shots: this.session.shots, ghosts, now };
  }
}
