// Simulated bad network, applied in the browser to everything the client sends and receives.
// The real transport is a WebSocket (TCP), so this models UDP-style trouble on top of it:
// delay (half the round trip each way), jitter, and loss of the messages a game would send
// unreliably (inputs and snapshots). Delivery stays in order, as on TCP.

export interface NetConditions {
  rttMs: number; // added round-trip time, 0..300
  jitterMs: number; // extra random delay per message, each way
  lossPct: number; // 0..20, only for droppable messages
}

export class FakeNetwork {
  conditions: NetConditions = { rttMs: 0, jitterMs: 0, lossPct: 0 };
  private lastOut = 0;
  private lastIn = 0;
  dropped = 0;

  constructor(private readonly random: () => number = Math.random) {}

  outgoing(deliver: () => void, droppable: boolean) {
    this.lastOut = this.schedule(deliver, droppable, this.lastOut);
  }

  incoming(deliver: () => void, droppable: boolean) {
    this.lastIn = this.schedule(deliver, droppable, this.lastIn);
  }

  private schedule(deliver: () => void, droppable: boolean, last: number): number {
    const c = this.conditions;
    if (droppable && c.lossPct > 0 && this.random() * 100 < c.lossPct) {
      this.dropped++;
      return last;
    }
    if (c.rttMs === 0 && c.jitterMs === 0) {
      deliver();
      return last;
    }
    const now = performance.now();
    const at = Math.max(now + c.rttMs / 2 + this.random() * c.jitterMs, last);
    setTimeout(deliver, at - now);
    return at;
  }
}
