# 3. Delta snapshots, area of interest and redundant inputs

Date: 2026-12-01 · Status: accepted

## Context
A game protocol over UDP has to live with loss; over WebSocket (TCP) nothing is lost, but the
debug overlay simulates loss so visitors can see what happens, and the design should not depend
on TCP's guarantees more than it must.

## Decision
- **Snapshots are deltas against the newest snapshot the client acknowledged** (Quake 3 style).
  Each input message carries that tick. The server keeps the last 64 snapshots it sent to each
  client; if the acknowledged one is unknown, it sends a full snapshot. A ship that did not change
  costs nothing; an unchanged world costs a 40-byte header.
- **Area of interest:** ships farther than 950 units are not sent, with a 10 % margin before they
  are dropped so they do not flicker at the edge. In an 1 600 × 1 000 arena this hides only the far
  corners; it matters more in larger maps and was kept small on purpose.
- **Inputs are sent redundantly:** each message repeats up to 4 unacknowledged inputs, so a lost
  message is covered by the next one. The server de-duplicates by sequence number.
- **One input per tick, from a short queue.** The server applies at most one input per player per
  tick (so a client cannot move faster by sending more). If two or more inputs have been waiting for
  15 ticks in a row, one is dropped, so jitter does not turn into a permanent extra delay; this
  showed up as a 3–4 input backlog (100+ ms) at 150 ms simulated latency before the fix.
- Events (shots, kills, pickups) ride in the snapshot of their tick only. If that snapshot is
  lost, the effect is not drawn; health and scores come from state, so nothing goes wrong.

## Consequences
- The client must keep the entity sets of recent snapshots to apply deltas; dropped snapshots are
  simply never used as a base, because the client only acknowledges what it received.
- Dropping a queued input causes a small misprediction, which reconciliation corrects and the
  client smooths over about 100 ms.
