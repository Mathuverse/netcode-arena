# 2. Raw WebSockets and a hand-written binary protocol

Date: 2026-12-01 · Status: accepted

## Context
The server sends every player a snapshot 30 times a second and receives 30 input messages a
second from each. The browser only offers TCP-based transports (WebSocket, WebTransport is not
available everywhere and Cloudflare's tunnel path is WebSocket-friendly), so the choice is about
framing and encoding.

## Options, with one measured snapshot
The same snapshot (8 ships in a busy room, from `SizeComparisonTests`) in each encoding:

| Encoding | Bytes |
|---|---:|
| JSON (System.Text.Json, camelCase) | 824 |
| MessagePack, objects as maps (field names included) | 532 |
| MessagePack, objects as positional arrays | 132 |
| **Hand-written binary, full** | **120** |
| **Hand-written binary, delta against an acknowledged snapshot** | **74** |

MessagePack sizes were measured with `@msgpack/msgpack` 3 on the JSON written by that test.

- **SignalR**: reconnection, groups and a JS client for free, but a hub method per message hides
  the tick timing, adds a negotiate round trip and its own framing, and its MessagePack protocol
  still carries invocation metadata on every message.
- **JSON over WebSocket**: easy to debug, 7× larger than the binary full snapshot.
- **MessagePack (positional)**: close to the hand-written size, but the delta encoding (a bitmask
  of changed fields per ship) still has to be written by hand, and it adds a dependency on both sides.

## Decision
Raw ASP.NET Core WebSockets, one binary frame per message, little-endian fields written with
`BinaryPrimitives` in C# and `DataView` in TypeScript. Positions are int16 on the simulation's
1/16 grid (lossless, see ADR 1). A golden file (`fixtures/golden/protocol.json`) holds messages
encoded by C#; the TypeScript tests decode them and must encode client messages to the same bytes.

## Consequences
- About 2.7 KB/s per player in practice (docs/perf), versus the ~25 KB/s JSON would need.
- No automatic reconnection: a dropped socket returns the player to the menu.
- Every message change touches two codecs and the golden file. The tests make a mismatch fail fast.
