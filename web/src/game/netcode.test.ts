import { describe, expect, it } from 'vitest';
import { FakeNetwork } from '../net/fakenet';
import type { OwnState, Snapshot } from '../net/protocol';
import { MAP } from '../sim/map';
import { stepMotion, type MotionState } from '../sim/motion';
import { Interpolator, lerpAngle } from './interpolation';
import { Predictor } from './prediction';

const toOwn = (m: MotionState): OwnState => ({
  x: m.x * 16, y: m.y * 16, vx: m.vx * 16, vy: m.vy * 16, boostTicks: m.boostTicks, hp: 100, shield: 0, flags: 1, respawnTicks: 0, cooldown: 0,
});

/** Server state is `lag` ticks behind the client; inputs zig-zag. */
function run(reconcile: boolean, lag: number) {
  const pred = new Predictor();
  const server: MotionState = { x: 120, y: 500, vx: 0, vy: 0, boostTicks: 0 };
  const history: { seq: number; state: MotionState }[] = [];
  pred.onSnapshot(toOwn(server), 0, reconcile, true);
  let maxError = 0;
  for (let seq = 1; seq <= 200; seq++) {
    const mx = Math.floor(seq / 20) % 2 === 0 ? 127 : -127;
    const my = Math.floor(seq / 13) % 2 === 0 ? 127 : 0;
    pred.applyInput(seq, mx, my, true);
    stepMotion(server, mx, my, MAP);
    history.push({ seq, state: { ...server } });
    const arrived = history[seq - 1 - lag];
    if (arrived) {
      pred.onSnapshot(toOwn(arrived.state), arrived.seq, reconcile, true);
      maxError = Math.max(maxError, pred.lastError);
    }
  }
  return { pred, maxError, server };
}

describe('prediction and reconciliation', () => {
  it('with reconciliation the prediction never needs correcting (same code as the server)', () => {
    const { pred, maxError, server } = run(true, 5);
    expect(maxError).toBe(0);
    expect(pred.state).toEqual(server);
    expect(pred.unacked).toBe(5);
  });

  it('without reconciliation every snapshot pulls the ship back', () => {
    const { maxError } = run(false, 5);
    expect(maxError).toBeGreaterThan(20); // ~5 ticks of travel at 280 u/s
  });

  it('a real misprediction is corrected and smoothed, not snapped', () => {
    const pred = new Predictor();
    const start: MotionState = { x: 800, y: 120, vx: 0, vy: 0, boostTicks: 0 };
    pred.onSnapshot(toOwn(start), 0, true, true);
    pred.applyInput(1, 127, 0, true);
    // The server says the input moved the ship less (e.g. it was late and repeated an idle input).
    const server = { ...start };
    stepMotion(server, 0, 0, MAP);
    pred.onSnapshot(toOwn(server), 1, true, true);
    expect(pred.lastError).toBeGreaterThan(0);
    expect(pred.state!.x + pred.smoothX).toBeCloseTo(800 + pred.lastError, 5); // drawn where it was
    pred.decay(0.5);
    expect(Math.abs(pred.smoothX)).toBeLessThan(0.01);
  });
});

describe('interpolation', () => {
  const snap = (tick: number, x: number, aim = 0): Snapshot => ({
    tick, baseTick: 0, ackSeq: 0, serverTickMicros: 0, phase: 0, phaseTicksLeft: 0, round: 1, pickupMask: 0,
    own: toOwn({ x: 0, y: 0, vx: 0, vy: 0, boostTicks: 0 }),
    entities: [{ x: x * 16, y: 0, aim, hp: 100, shield: 0, flags: 1 }], shots: [], kills: [], pickupsTaken: [], bytes: 0,
  });

  it('draws between the two snapshots around the render time', () => {
    const it = new Interpolator();
    it.push(snap(10, 100), 0);
    it.push(snap(11, 110), 33);
    expect(it.sample(10.5).get(0)!.x).toBeCloseTo(105);
    expect(it.sample(10).get(0)!.x).toBe(100);
  });

  it('holds the newest state and counts it when the buffer runs dry', () => {
    const it = new Interpolator();
    it.push(snap(10, 100), 0);
    expect(it.sample(12).get(0)!.x).toBe(100);
    expect(it.starved).toBe(1);
  });

  it('render time trails the server clock by the delay', () => {
    const it = new Interpolator();
    it.push(snap(300, 0), 1000);
    expect(it.renderTick(1000, 100)).toBeCloseTo(297, 5);
  });

  it('turns the short way round', () => {
    expect(lerpAngle(3, -3, 0.5)).toBeCloseTo(Math.PI, 1);
  });
});

describe('fake network', () => {
  it('passes everything straight through when off', () => {
    const net = new FakeNetwork();
    let n = 0;
    net.outgoing(() => n++, true);
    net.incoming(() => n++, true);
    expect(n).toBe(2);
  });

  it('drops only droppable messages, at the configured rate', () => {
    let seed = 1;
    const rnd = () => ((seed = (seed * 16807) % 2147483647) / 2147483647);
    const net = new FakeNetwork(rnd);
    net.conditions = { rttMs: 0, jitterMs: 0, lossPct: 20 };
    let got = 0;
    for (let i = 0; i < 1000; i++) net.incoming(() => got++, true);
    for (let i = 0; i < 100; i++) net.incoming(() => got++, false);
    expect(net.dropped).toBeGreaterThan(150);
    expect(net.dropped).toBeLessThan(250);
    expect(got).toBe(1100 - net.dropped);
  });
});
