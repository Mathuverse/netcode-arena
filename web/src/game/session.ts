import { FakeNetwork } from '../net/fakenet';
import { MsgType, decodeServer, encodeInput, encodeJoin, encodePing, encodeSettings, ClientFlags, ErrorCode, type EntityState, type InputCmd, type RosterEntry, type ScoreEntry, type Snapshot, type Welcome } from '../net/protocol';

export const ERROR_TEXT: Record<number, string> = {
  [ErrorCode.RoomNotFound]: 'No room with that code.',
  [ErrorCode.RoomFull]: 'That room is full.',
  [ErrorCode.ServerFull]: 'The server is full right now. Try again in a minute.',
  [ErrorCode.BadMessage]: 'The server did not understand the client.',
  [ErrorCode.TooManyMessages]: 'Too many messages.',
};

export interface ShotFx { x0: number; y0: number; x1: number; y1: number; hit: boolean; shooter: number; at: number; line?: boolean }

/**
 * One connection to the server. Phase 2: no prediction, no interpolation — the renderer draws
 * the newest snapshot as is. Later phases hang their logic off this class.
 */
export class GameSession {
  private ws!: WebSocket;
  private readonly bases = new Map<number, (EntityState | null)[]>();
  private readonly unacked: InputCmd[] = [];
  private seq = 0;
  private pingTimer = 0;
  private keepaliveTimer = 0;

  readonly net = new FakeNetwork();
  welcome?: Welcome;
  latest?: Snapshot;
  roster = new Map<number, RosterEntry>();
  scores = new Map<number, ScoreEntry>();
  rtt = 0;
  readonly shots: ShotFx[] = [];
  readonly kills: { killer: number; victim: number; at: number }[] = [];
  /** With prediction on, the player's own tracers are drawn locally; the server's copy only adds the hit spark. */
  hideShooter = -1;
  onClose?: (reason: string) => void;
  onSnapshot?: (s: Snapshot) => void;

  connect(mode: number, code: string, name: string, lagComp: boolean): Promise<Welcome> {
    const proto = location.protocol === 'https:' ? 'wss' : 'ws';
    this.ws = new WebSocket(`${proto}://${location.host}/ws`);
    this.ws.binaryType = 'arraybuffer';
    return new Promise((resolve, reject) => {
      let settled = false;
      this.ws.onopen = () => this.ws.send(encodeJoin(mode, code, name, lagComp ? ClientFlags.LagCompensation : 0));
      this.ws.onerror = () => { if (!settled) { settled = true; reject(new Error('Could not reach the server.')); } };
      this.ws.onclose = () => {
        this.stopTimers();
        if (!settled) { settled = true; reject(new Error('The server closed the connection.')); }
        else this.onClose?.('Disconnected from the server.');
      };
      this.ws.onmessage = (e) => {
        const bytes = new Uint8Array(e.data as ArrayBuffer);
        // Snapshots may be "lost" by the fake network; everything else is delivered (late, in order).
        this.net.incoming(() => handle(bytes), bytes[0] === MsgType.Snapshot && settled);
      };
      const handle = (bytes: Uint8Array) => {
        if (this.closed) return;
        const msg = decodeServer(bytes, (t) => this.bases.get(t));
        switch (msg.type) {
          case 'welcome':
            this.welcome = msg.msg;
            settled = true;
            this.startTimers();
            resolve(msg.msg);
            break;
          case 'error':
            if (!settled) { settled = true; reject(new Error(ERROR_TEXT[msg.code] ?? 'Error.')); }
            break;
          case 'snapshot':
            this.onSnapshotMsg(msg.msg);
            break;
          case 'roster':
            this.roster = new Map(msg.entries.map((r) => [r.slot, r]));
            break;
          case 'scores':
            this.scores = new Map(msg.entries.map((s) => [s.slot, s]));
            break;
          case 'pong':
            this.rtt = (performance.now() >>> 0) - msg.clientTime;
            break;
        }
      };
    });
  }

  private onSnapshotMsg(s: Snapshot) {
    this.bases.set(s.tick, s.entities);
    for (const t of this.bases.keys()) if (t < s.tick - 64) this.bases.delete(t);
    if (this.latest && s.tick <= this.latest.tick) return; // out of order (cannot happen on TCP, can with the fake network)
    this.latest = s;
    const now = performance.now();
    for (const sh of s.shots) {
      const own = sh.shooter === this.hideShooter;
      if (own && sh.target === 255) continue;
      this.shots.push({ x0: sh.x0 / 16, y0: sh.y0 / 16, x1: sh.x1 / 16, y1: sh.y1 / 16, hit: sh.target !== 255, shooter: sh.shooter, at: now, line: !own });
    }
    for (const [killer, victim] of s.kills) this.kills.push({ killer, victim, at: now });
    this.onSnapshot?.(s);
  }

  /** Called once per client tick (30 Hz) with the sampled input. */
  sendInput(moveX: number, moveY: number, aimX: number, aimY: number, fire: boolean, viewTick: number, viewFrac: number): InputCmd {
    const cmd: InputCmd = { seq: ++this.seq, moveX, moveY, aimX, aimY, fire, viewTick, viewFrac };
    const acked = this.latest?.ackSeq ?? 0;
    while (this.unacked.length && this.unacked[0]!.seq <= acked) this.unacked.shift();
    this.unacked.push(cmd);
    while (this.unacked.length > 4) this.unacked.shift();
    this.send(encodeInput(this.latest?.tick ?? 0, this.unacked));
    return cmd;
  }

  setLagCompensation(on: boolean) { this.send(encodeSettings(on ? ClientFlags.LagCompensation : 0)); }

  private closed = false;

  close() {
    this.closed = true;
    this.stopTimers();
    this.ws.onclose = null;
    this.ws.close();
  }

  private send(b: Uint8Array<ArrayBuffer>) {
    this.net.outgoing(() => { if (this.ws.readyState === WebSocket.OPEN) this.ws.send(b); }, b[0] === MsgType.Input);
  }

  private startTimers() {
    this.pingTimer = window.setInterval(() => this.send(encodePing(performance.now() >>> 0)), 1000);
    // Sablier only sees HTTP requests; an open WebSocket alone would let the container sleep mid-game.
    this.keepaliveTimer = window.setInterval(() => { fetch('/api/keepalive', { cache: 'no-store' }).catch(() => {}); }, 60_000);
  }

  private stopTimers() {
    clearInterval(this.pingTimer);
    clearInterval(this.keepaliveTimer);
  }
}
