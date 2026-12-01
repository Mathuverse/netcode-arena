import { readFileSync } from 'node:fs';
import { describe, expect, it } from 'vitest';
import { decodeServer, encodeInput, encodeJoin, encodePing, encodeSettings, type EntityState } from './protocol';

const golden: Record<string, string> = JSON.parse(
  readFileSync(new URL('../../../fixtures/golden/protocol.json', import.meta.url), 'utf8'),
);
const bytes = (key: string) => Uint8Array.from(Buffer.from(golden[key]!, 'hex'));
const hex = (b: Uint8Array) => Buffer.from(b).toString('hex');
const none = () => undefined;

describe('protocol: server messages written by C#', () => {
  it('welcome', () => {
    expect(decodeServer(bytes('welcome'), none)).toEqual({
      type: 'welcome', msg: { slot: 3, roomCode: 'KQZT', isPrivate: true, tickRate: 30, maxPlayers: 8, serverTick: 123456 },
    });
  });

  it('roster with UTF-8 names', () => {
    expect(decodeServer(bytes('roster'), none)).toEqual({
      type: 'roster',
      entries: [
        { slot: 0, isBot: false, name: 'Mathu' },
        { slot: 2, isBot: true, name: 'Bot Vega' },
        { slot: 3, isBot: false, name: 'Élodie' },
      ],
    });
  });

  it('scores, pong, error', () => {
    expect(decodeServer(bytes('scores'), none)).toEqual({ type: 'scores', entries: [{ slot: 0, kills: 12, deaths: 3 }, { slot: 2, kills: 300, deaths: 65535 }] });
    expect(decodeServer(bytes('pong'), none)).toEqual({ type: 'pong', clientTime: 4_000_000_000 });
    expect(decodeServer(bytes('error'), none)).toEqual({ type: 'error', code: 2 });
  });

  it('full snapshot, then a delta against it', () => {
    const full = decodeServer(bytes('snapshotFull'), none);
    if (full.type !== 'snapshot') throw new Error('not a snapshot');
    const s = full.msg;
    expect([s.tick, s.baseTick, s.ackSeq, s.serverTickMicros, s.phase, s.phaseTicksLeft, s.round, s.pickupMask]).toEqual([100, 0, 42, 1234, 0, 5000, 3, 0b1011]);
    expect(s.own).toEqual({ x: 1920, y: 1920, vx: -64, vy: 320, boostTicks: 12, hp: 75, shield: 50, flags: 9, respawnTicks: 0, cooldown: 3 });
    expect(s.entities).toEqual([
      { x: 1920, y: 1920, aim: 64, hp: 75, shield: 50, flags: 9 },
      null,
      { x: 16000, y: 8000, aim: 200, hp: 100, shield: 0, flags: 3 },
      { x: -5, y: 25000, aim: 0, hp: 0, shield: 0, flags: 0 },
      null, null, null, null,
    ]);
    expect(s.shots).toEqual([
      { shooter: 0, x0: 1920, y0: 1920, x1: 9000, y1: 1920, target: 2, rewindMs: 268 },
      { shooter: 2, x0: 16000, y0: 8000, x1: 100, y1: 100, target: 255, rewindMs: 0 },
    ]);
    expect(s.kills).toEqual([[0, 3]]);
    expect(s.pickupsTaken).toEqual([[2, 1]]);

    const store = new Map<number, (EntityState | null)[]>([[100, s.entities]]);
    const delta = decodeServer(bytes('snapshotDelta'), (t) => store.get(t));
    if (delta.type !== 'snapshot') throw new Error('not a snapshot');
    expect(delta.msg.baseTick).toBe(100);
    expect(delta.msg.entities).toEqual([
      { x: 1936, y: 1920, aim: 64, hp: 75, shield: 50, flags: 9 },
      null,
      { x: 16000, y: 8000, aim: 200, hp: 100, shield: 0, flags: 3 },
      null,
      null,
      { x: 800, y: 800, aim: 1, hp: 100, shield: 0, flags: 1 },
      null, null,
    ]);
    // The base must not be mutated by applying the delta.
    expect(s.entities[0]!.x).toBe(1920);
    expect(() => decodeServer(bytes('snapshotDelta'), none)).toThrow(/unknown delta base/);
  });

  it('truncated snapshot throws', () => {
    const b = bytes('snapshotFull');
    expect(() => decodeServer(b.subarray(0, b.length - 3), none)).toThrow(/truncated/);
  });
});

describe('protocol: client messages match the C# encoder byte for byte', () => {
  it('join', () => expect(hex(encodeJoin(2, 'KQZT', 'Élodie', 1))).toBe(golden.join));
  it('input', () => {
    expect(hex(encodeInput(987654, [
      { seq: 41, moveX: 127, moveY: -127, aimX: 300, aimY: -200, fire: false, viewTick: 1000, viewFrac: 0 },
      { seq: 42, moveX: 0, moveY: 90, aimX: -32768, aimY: 32767, fire: true, viewTick: 1001, viewFrac: 255 },
    ]))).toBe(golden.input);
  });
  it('settings and ping', () => {
    expect(hex(encodeSettings(0))).toBe(golden.settings);
    expect(hex(encodePing(123456789))).toBe(golden.ping);
  });
});
