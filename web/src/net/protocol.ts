// Mirror of src/Arena.Protocol. protocol.test.ts checks it against bytes written by the C# code
// (fixtures/golden/protocol.json). Little-endian everywhere.

export const MsgType = {
  Join: 0x01, Input: 0x02, Settings: 0x03, Ping: 0x04,
  Welcome: 0x81, Snapshot: 0x82, Pong: 0x83, Roster: 0x84, Error: 0x85, Scores: 0x86,
} as const;

export const JoinMode = { QuickPlay: 0, CreatePrivate: 1, JoinPrivate: 2 } as const;
export const ClientFlags = { None: 0, LagCompensation: 1 } as const;
export const EntityFlags = { Alive: 1, Protected: 2, Boosted: 4, Shielded: 8 } as const;
export const ErrorCode = { RoomNotFound: 1, RoomFull: 2, ServerFull: 3, BadMessage: 4, TooManyMessages: 5 } as const;
export const NO_TARGET = 255;
export const WIRE_QUANTUM = 16;

export interface InputCmd {
  seq: number;
  moveX: number; // -127..127
  moveY: number;
  aimX: number; // int16
  aimY: number;
  fire: boolean;
  viewTick: number;
  viewFrac: number; // 0..255
}

export interface EntityState { x: number; y: number; aim: number; hp: number; shield: number; flags: number }
export interface OwnState {
  x: number; y: number; vx: number; vy: number;
  boostTicks: number; hp: number; shield: number; flags: number; respawnTicks: number; cooldown: number;
}
export interface ShotWire { shooter: number; x0: number; y0: number; x1: number; y1: number; target: number; rewindMs: number }

export interface Snapshot {
  tick: number;
  baseTick: number;
  ackSeq: number;
  serverTickMicros: number;
  phase: number; // 0 playing, 1 intermission
  phaseTicksLeft: number;
  round: number;
  own: OwnState; // positions in wire units (1/16 world unit)
  pickupMask: number;
  entities: (EntityState | null)[];
  shots: ShotWire[];
  kills: [killer: number, victim: number][];
  pickupsTaken: [player: number, pickup: number][];
  bytes: number;
}

export interface Welcome { slot: number; roomCode: string; isPrivate: boolean; tickRate: number; maxPlayers: number; serverTick: number }
export interface RosterEntry { slot: number; isBot: boolean; name: string }
export interface ScoreEntry { slot: number; kills: number; deaths: number }

export type ServerMessage =
  | { type: 'welcome'; msg: Welcome }
  | { type: 'snapshot'; msg: Snapshot }
  | { type: 'pong'; clientTime: number }
  | { type: 'roster'; entries: RosterEntry[] }
  | { type: 'scores'; entries: ScoreEntry[] }
  | { type: 'error'; code: number };

const utf8 = new TextEncoder();
const utf8d = new TextDecoder();

class Writer {
  private readonly view: DataView;
  private readonly bytes: Uint8Array;
  length = 0;
  constructor(size: number) {
    this.bytes = new Uint8Array(size);
    this.view = new DataView(this.bytes.buffer);
  }
  u8(v: number) { this.view.setUint8(this.length, v); this.length += 1; }
  i8(v: number) { this.view.setInt8(this.length, v); this.length += 1; }
  i16(v: number) { this.view.setInt16(this.length, v, true); this.length += 2; }
  u32(v: number) { this.view.setUint32(this.length, v >>> 0, true); this.length += 4; }
  str(s: string) {
    const b = utf8.encode(s);
    if (b.length > 255) throw new Error('string too long');
    this.u8(b.length);
    this.bytes.set(b, this.length);
    this.length += b.length;
  }
  code(c: string) { for (let i = 0; i < 4; i++) this.u8(i < c.length ? c.charCodeAt(i) : 32); }
  done(): Uint8Array<ArrayBuffer> { return this.bytes.slice(0, this.length); }
}

class Reader {
  private readonly view: DataView;
  pos = 0;
  constructor(private readonly bytes: Uint8Array) {
    this.view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
  }
  private need(n: number) { if (this.pos + n > this.bytes.length) throw new Error('message truncated'); }
  u8() { this.need(1); return this.view.getUint8(this.pos++); }
  u16() { this.need(2); const v = this.view.getUint16(this.pos, true); this.pos += 2; return v; }
  i16() { this.need(2); const v = this.view.getInt16(this.pos, true); this.pos += 2; return v; }
  u32() { this.need(4); const v = this.view.getUint32(this.pos, true); this.pos += 4; return v; }
  str() { const n = this.u8(); this.need(n); const s = utf8d.decode(this.bytes.subarray(this.pos, this.pos + n)); this.pos += n; return s; }
  code() { let s = ''; for (let i = 0; i < 4; i++) s += String.fromCharCode(this.u8()); return s.trim().toUpperCase(); }
}

// ---- client -> server ----

export function encodeJoin(mode: number, code: string, name: string, flags: number): Uint8Array<ArrayBuffer> {
  const w = new Writer(64);
  w.u8(MsgType.Join);
  w.u8(mode);
  w.code(code);
  w.str(name.slice(0, 16));
  w.u8(flags);
  return w.done();
}

export function encodeInput(ackTick: number, cmds: readonly InputCmd[]): Uint8Array<ArrayBuffer> {
  const w = new Writer(6 + cmds.length * 16);
  w.u8(MsgType.Input);
  w.u32(ackTick);
  w.u8(cmds.length);
  for (const c of cmds) {
    w.u32(c.seq);
    w.i8(c.moveX);
    w.i8(c.moveY);
    w.i16(c.aimX);
    w.i16(c.aimY);
    w.u8(c.fire ? 1 : 0);
    w.u32(c.viewTick);
    w.u8(c.viewFrac);
  }
  return w.done();
}

export function encodeSettings(flags: number): Uint8Array<ArrayBuffer> {
  return Uint8Array.of(MsgType.Settings, flags);
}

export function encodePing(clientTimeMs: number): Uint8Array<ArrayBuffer> {
  const w = new Writer(5);
  w.u8(MsgType.Ping);
  w.u32(clientTimeMs);
  return w.done();
}

// ---- server -> client ----

/** Decodes any server message. baseLookup returns the entities of an earlier snapshot by tick. */
export function decodeServer(bytes: Uint8Array, baseLookup: (tick: number) => (EntityState | null)[] | undefined): ServerMessage {
  const r = new Reader(bytes);
  const type = r.u8();
  switch (type) {
    case MsgType.Welcome:
      return { type: 'welcome', msg: { slot: r.u8(), roomCode: r.code(), isPrivate: r.u8() !== 0, tickRate: r.u8(), maxPlayers: r.u8(), serverTick: r.u32() } };
    case MsgType.Snapshot:
      return { type: 'snapshot', msg: decodeSnapshot(r, bytes.length, baseLookup) };
    case MsgType.Pong:
      return { type: 'pong', clientTime: r.u32() };
    case MsgType.Roster: {
      const n = r.u8();
      const entries: RosterEntry[] = [];
      for (let i = 0; i < n; i++) entries.push({ slot: r.u8(), isBot: r.u8() !== 0, name: r.str() });
      return { type: 'roster', entries };
    }
    case MsgType.Scores: {
      const n = r.u8();
      const entries: ScoreEntry[] = [];
      for (let i = 0; i < n; i++) entries.push({ slot: r.u8(), kills: r.u16(), deaths: r.u16() });
      return { type: 'scores', entries };
    }
    case MsgType.Error:
      return { type: 'error', code: r.u8() };
    default:
      throw new Error(`unknown message type ${type}`);
  }
}

const F_POS = 1, F_AIM = 2, F_HP = 4, F_SHIELD = 8, F_FLAGS = 16, F_REMOVED = 128;

function decodeSnapshot(r: Reader, size: number, baseLookup: (tick: number) => (EntityState | null)[] | undefined): Snapshot {
  const tick = r.u32();
  const baseTick = r.u32();
  const ackSeq = r.u32();
  const serverTickMicros = r.u16();
  const phase = r.u8();
  const phaseTicksLeft = r.u16();
  const round = r.u16();
  const own: OwnState = {
    x: r.i16(), y: r.i16(), vx: r.i16(), vy: r.i16(),
    boostTicks: r.u8(), hp: r.u8(), shield: r.u8(), flags: r.u8(), respawnTicks: r.u8(), cooldown: r.u8(),
  };
  const pickupMask = r.u8();
  const slots = r.u8();

  let base: (EntityState | null)[] = [];
  if (baseTick !== 0) {
    const found = baseLookup(baseTick);
    if (!found) throw new Error(`unknown delta base ${baseTick}`);
    base = found;
  }
  const entities: (EntityState | null)[] = [];
  for (let i = 0; i < slots; i++) entities.push(base[i] ? { ...base[i]! } : null);

  const count = r.u8();
  for (let n = 0; n < count; n++) {
    const slot = r.u8();
    const mask = r.u8();
    if (slot >= slots) throw new Error('slot out of range');
    if (mask & F_REMOVED) { entities[slot] = null; continue; }
    const e = entities[slot] ?? { x: 0, y: 0, aim: 0, hp: 0, shield: 0, flags: 0 };
    if (mask & F_POS) { e.x = r.i16(); e.y = r.i16(); }
    if (mask & F_AIM) e.aim = r.u8();
    if (mask & F_HP) e.hp = r.u8();
    if (mask & F_SHIELD) e.shield = r.u8();
    if (mask & F_FLAGS) e.flags = r.u8();
    entities[slot] = e;
  }

  const shots: ShotWire[] = [];
  for (let n = r.u8(); n > 0; n--) shots.push({ shooter: r.u8(), x0: r.i16(), y0: r.i16(), x1: r.i16(), y1: r.i16(), target: r.u8(), rewindMs: r.u8() * 2 });
  const kills: [number, number][] = [];
  for (let n = r.u8(); n > 0; n--) kills.push([r.u8(), r.u8()]);
  const pickupsTaken: [number, number][] = [];
  for (let n = r.u8(); n > 0; n--) pickupsTaken.push([r.u8(), r.u8()]);

  return { tick, baseTick, ackSeq, serverTickMicros, phase, phaseTicksLeft, round, own, pickupMask, entities, shots, kills, pickupsTaken, bytes: size };
}
