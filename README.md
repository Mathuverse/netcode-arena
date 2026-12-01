# Netcode Arena

A browser arena game where the server decides everything, with client prediction, reconciliation, interpolation and lag compensation you can switch off one at a time.

![Netcode Arena at 150 ms of simulated latency: the overlay switches every technique off halfway through](docs/media/arena.gif)

[Higher-quality video (MP4, 13 s)](docs/media/arena.mp4) · **Try it live: [arena.mathuverse.dev](https://arena.mathuverse.dev)** (it sleeps when nobody plays; the first visit takes a few seconds to wake it)

Move with WASD or the arrow keys, aim with the mouse, click to fire. On a phone: left thumb moves, right thumb aims and fires. Press `~` for the netcode overlay: add up to 300 ms of latency, jitter and packet loss, then switch each technique off and feel the difference. Bots fill empty slots, rounds last 3 minutes, and nothing is stored.

## What it shows
- **A server-authoritative simulation in .NET** at a fixed 30 Hz on its own thread. Browsers send only what the player pressed; the server never accepts a position.
- **The same movement code on both sides, proven identical**: the C# simulation and its TypeScript port replay 16 recorded runs of 300 ticks and must produce bit-identical doubles ([ADR 1](docs/adr/0001-one-simulation-two-languages.md)).
- **The four classic techniques, each behind a toggle**, with ghosts that show the raw server positions and live graphs of round trip, server tick time, snapshot size and unacknowledged inputs.
- **A compact binary protocol** with delta snapshots and area-of-interest filtering, about 2.7 KB/s per player.
- **Measurements, not claims**: tick time and bandwidth from a headless load tester, input delay and hit rates from Playwright tests.

## Measured
Numbers from this repo's own tools; how each was measured is linked.

| What | Result | How |
|---|---|---|
| Own ship moves after a key press, 150 ms simulated round trip | **15–18 ms** with prediction, **222–229 ms** without (medians of 5 presses, 2 runs) | `web/e2e/arena.spec.ts`, headless Chrome against the production container |
| Same test on the live site, through Cloudflare | 16 ms with prediction, 307 ms without (round trip measured in game: ~250 ms, i.e. 150 simulated + ~100 real) | `ARENA_URL=https://arena.mathuverse.dev npx playwright test e2e/arena.spec.ts` |
| Cold start on the homelab (container asleep → `/health` 200) | 6.4 s locally, 6.7 s through Cloudflare | `curl` through Traefik + Sablier on the homelab |
| A game outlasting Sablier's 15-minute session | stayed connected for 17 min on the live site, snapshots advancing every minute | headless Chrome soak run; the client calls `/api/keepalive` every 60 s ([ADR 5](docs/adr/0005-hosting-one-tick-thread-no-database.md)) |
| Shots aimed at the drawn target, 150 ms, target strafing | **16/16, 16/16, 11/11** hits with lag compensation; 67 %, 70 %, 36 % without | `web/e2e/lagcomp.spec.ts`, two headless Chrome players ([ADR 4](docs/adr/0004-hitscan-and-lag-compensation.md)) |
| Snapshot of 8 ships | 120 B full, 74 B as a delta (824 B as JSON) | `SizeComparisonTests` ([ADR 2](docs/adr/0002-websockets-and-a-hand-written-binary-protocol.md)) |
| Server tick time, p50 / p99 | 8 players: 0.06 / 0.12 ms · 50: 0.19 / 0.29 ms · 200: 0.33 / 3.5 ms (budget 33.3 ms) | `src/Arena.LoadTest`, 60 s runs ([docs/perf](docs/perf/README.md)) |
| Bandwidth per player | about 2.7 KB/s at 8, 50 and 200 players | same |
| Server CPU (share of one core) | 7.7 % at 8 players, 20.6 % at 50, 53.8 % at 200 | same |

Load tests ran on a MacBook Pro (Apple M4, 10 cores, 16 GB) on battery, with the load generator on the same machine. They give an order of magnitude, not a benchmark.

## Architecture

```mermaid
flowchart LR
  subgraph Browser
    I[Input 30 Hz] --> P[Prediction<br/>shared motion code]
    S[Snapshots] --> R[Reconciliation<br/>replay unacked inputs]
    S --> N[Interpolation<br/>100 ms behind]
    P --> V[Canvas renderer]
    R --> P
    N --> V
    F[Fake network<br/>latency · jitter · loss] 
  end
  subgraph Server [.NET 10 · one container]
    WS[WebSocket handler<br/>origin check · rate limits] --> Q[Per-player input queue]
    T[Tick thread 30 Hz] --> Q
    T --> W[World per room<br/>movement · hitscan · pickups · rounds]
    T --> B[Bots]
    W --> H[12-tick position history<br/>lag compensation]
    T --> E[Snapshot encoder<br/>delta vs ack · area of interest]
  end
  I -- input + view time --> F --> WS
  E -- binary snapshot --> F --> S
```

### One input's round trip

```mermaid
sequenceDiagram
  participant B as Browser
  participant S as Server (30 Hz)
  B->>B: tick 41: sample keys, move ship now (prediction)
  B->>S: input seq 41 (+ seq 38-40 again), view time 1180.4
  Note over S: queued, applied on the next tick (one per tick)
  S->>S: tick 1190: apply seq 41, fire? rewind others to 1180.4 and test the ray
  S->>B: snapshot 1190: ack seq 41, your exact state, others as a delta
  B->>B: reset ship to the server state, replay seq 42-45 (reconciliation)
  B->>B: draw others at tick ~1187 between two snapshots (interpolation)
```

### Lag compensation

```mermaid
flowchart LR
  A[Shooter sees target<br/>at view time T] --> B[Input carries T]
  B --> C[Server at tick T+n:<br/>rewind = min n, 200 ms lag + 100 ms interpolation]
  C --> D[Interpolate every other ship<br/>from the 12-tick history]
  D --> E{Ray hits a ship<br/>before a wall?}
  E -- yes --> F[Damage]
  E -- no --> G[Miss]
```

## Run locally

```bash
docker compose up --build        # http://localhost:8080
```

Or with hot reload:

```bash
dotnet run --project src/Arena.Server --urls http://localhost:5080
cd web && npm ci && npm run dev  # http://localhost:5173 (proxies /ws and /api to the server)
```

Needs the .NET 10 SDK and Node 22. Nothing else: no database, no keys, no `.env`.

## Repository

| Path | What |
|---|---|
| `src/Arena.Sim` | Deterministic simulation: movement, walls, hitscan with rewind history, pickups, rounds. Pure, no I/O |
| `src/Arena.Protocol` | Binary messages and the delta snapshot codec |
| `src/Arena.Server` | ASP.NET Core: tick thread, rooms, bots, WebSocket handler, `/health`, `/metrics` |
| `src/Arena.Client` | Headless C# client (tests and load tester) |
| `src/Arena.LoadTest` | N simulated players over real WebSockets |
| `web/` | Vite + TypeScript + Canvas client: prediction, interpolation, overlay, sound, touch sticks |
| `shared/map.json` | The one map, read by both server and client |
| `fixtures/golden/` | Golden vectors and bytes the C# and TypeScript tests share |
| `docs/adr/` | Decision records |

## Design decisions and trade-offs
- [ADR 1](docs/adr/0001-one-simulation-two-languages.md): C# simulation, TypeScript port of the predicted part, bit-identical by test. No trigonometry in the predicted code, positions on a 1/16 grid. Ships pass through each other, because the client cannot predict other ships exactly.
- [ADR 2](docs/adr/0002-websockets-and-a-hand-written-binary-protocol.md): raw WebSockets and a hand-written binary format, compared with SignalR, JSON and MessagePack (measured sizes).
- [ADR 3](docs/adr/0003-delta-snapshots-and-redundant-inputs.md): deltas against the acknowledged snapshot, area of interest, redundant inputs, and draining input queues that stay deep.
- [ADR 4](docs/adr/0004-hitscan-and-lag-compensation.md): hitscan instead of travelling projectiles, and a rewind cap of 200 ms of lag *plus* the 100 ms interpolation delay. Both differ from the original brief, for reasons measured there.
- [ADR 5](docs/adr/0005-hosting-one-tick-thread-no-database.md): one tick thread, no database, thread-pool spinning off, and keeping the container awake behind Sablier while a WebSocket is open.

**Anti-cheat, the basic kind:** inputs only (one per tick, so no speed hacks), fire-rate cap, line of sight checked against the walls, rewind capped, message size and rate limits, WebSocket origin check, per-IP connection limits.

**Demo mode:** rate-limited HTTP API, 10 rooms of 8 ships at most, `Content-Security-Policy` with `frame-ancestors 'self' https://mathuverse.dev`, `connect-src 'self'`, fonts self-hosted, no cookies, nothing stored.

## How it's tested
- **.NET (55 tests)**: movement and walls, 10 000-tick determinism, replay from a saved state, combat, lag compensation hit/miss, pickups and rounds; protocol round trips, truncated and hostile messages; the server over real WebSockets (joining, private codes, inputs and acks, delta snapshots, origin check, malformed messages); area of interest, input queue, bots over a full round.
- **TypeScript (34 tests, Vitest)**: motion replays the C# golden vectors bit for bit; the decoder reads C#-encoded bytes and the encoder writes identical bytes; prediction, reconciliation, interpolation and the fake network.
- **Playwright**: joining and the overlay, and the two measurements in the table above. CI runs the first file against the built container on every push.
- **CI**: build and tests, Playwright against the container, then a multi-arch image (`linux/amd64`, `linux/arm64`) at `ghcr.io/mathuverse/netcode-arena:main`.

## Known limitations
- The transport is TCP. Packet loss in the overlay is simulated in the browser; real loss on a WebSocket shows up as delay, not loss.
- Hitscan only: there are no travelling projectiles to predict.
- One map, one weapon. Bots navigate with feelers and waypoints, not a path graph, and sometimes hug walls.
- A server restart ends every game; a dropped connection returns to the menu instead of reconnecting.
- Load-test numbers come from one laptop with the load generator on the same machine; the homelab container (1 CPU, 384 MB) was not load-tested at 200 players.

## What I'd do next
- WebTransport (datagrams) where available, keeping WebSockets as the fallback, to make loss real instead of simulated.
- Adaptive interpolation delay from measured jitter instead of a fixed 100 ms.
- A second weapon with travelling projectiles and their own lag-compensation model.
- Reconnect into the same slot within a few seconds.
- Load-test the container itself on the homelab, with the generator on another machine.

## Licence
MIT. Art and sound are original: ships and effects are drawn in code, sounds are synthesised with the Web Audio API.
