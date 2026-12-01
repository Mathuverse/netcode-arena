# Server performance: how it was measured

All numbers here come from `src/Arena.LoadTest` runs on 2026-12-01. The raw results are in
[`runs.jsonl`](runs.jsonl) (one JSON object per run).

## Setup
- **Hardware:** MacBook Pro (Mac16,1), Apple M4 (4 performance + 6 efficiency cores), 16 GB RAM,
  macOS 27.0.1, **on battery**. The load generator ran on the same machine as the server, so both
  compete for the same cores.
- **Server:** Release build, run natively (not in a container), with
  `Arena__MaxRooms=40 Arena__BotFill=0 Arena__MaxConnectionsPerIp=1000` so that every player is a
  load-test client and no server bots are added.
- **Load:** `dotnet run -c Release --project src/Arena.LoadTest -- --url http://localhost:5090 --players N --seconds 60`.
  Each simulated player joins Quick play (rooms fill up to 8), then sends one input message every
  33 ms: a random-walk stick held for 0.3–2 s, an aim that sweeps round, fire one third of the time,
  and a ping once a second. 10 s of warm-up, then 60 s of measurement.

## What is measured
- **Tick time:** wall-clock time of one whole server tick (every room: take inputs, run the
  simulation, build and encode one snapshot per player, hand them to the sockets), recorded by the
  server for the last 1 800 ticks (60 s) and read from `/metrics` at the end of the run.
  The budget at 30 Hz is 33.3 ms.
- **Bytes per player per second:** server side, snapshot + roster + score payloads plus the
  WebSocket frame header (2–4 bytes), averaged over the 60 one-second samples. TCP/IP and TLS
  overhead are not included. The client-side figure (payload only) is in the raw file.
- **Server CPU:** process CPU time used during the 60 s, as a percentage of one core.
- **Memory:** process working set at the end of the run.

## Results

| Players | Rooms | Tick p50 | Tick p99 | Tick max | Bytes/s per player | Server CPU (1 core) | Working set |
|---:|---:|---:|---:|---:|---:|---:|---:|
| 8 | 1 | 0.056 ms | 0.118 ms | 3.5 ms | 2 700 | 7.7 % | 85 MB |
| 50 | 7 | 0.191 ms | 0.292 ms | 9.3 ms | 2 623 | 20.6 % | 71 MB |
| 200 | 25 | 0.327 ms | 3.53 ms | 11.6 ms | 2 677 | 53.8 % | 79 MB |

No tick overran its 33 ms slot in any run. Every player received 30 snapshots a second.

Bandwidth per player stays flat (about 2.7 KB/s, roughly 21 kbit/s) as the server grows, because
each player only gets their own room's ships, as deltas against the last snapshot they acknowledged.

## A finding along the way: thread-pool spinning
The first set of runs ([`runs-default-threadpool-spin.jsonl`](runs-default-threadpool-spin.jsonl))
had almost the same tick times but used **21.8 %** of a core at 8 players and **81.5 %** at 200.
A CPU sample (`/usr/bin/sample`) showed the time going to thread-pool workers spinning
(`swtch_pri`, `SpinWait`) between the many small socket reads and writes, not to game code: with
no players connected the process used 0.6 % of a core. Setting
`System.Threading.ThreadPool.UnfairSemaphoreSpinLimit` to 0 (in `Arena.Server.csproj`) brought
it to **7.7 %** at 8 players and **53.8 %** at 200, with the same bandwidth. This matters on the
homelab, where the container gets one CPU.

## Limits of these numbers
- One machine, load generator included, on battery: treat them as an order of magnitude, not a
  benchmark.
- The tick p99 at 200 players (3.5 ms) is about 10 % of the tick budget. I did not dig into what
  causes those spikes (garbage collection and the load generator sharing the cores are the likely
  suspects).
- The homelab container is limited to 1 CPU and 384 MB, and capped at 10 rooms of 8 players; it was
  not load-tested at 200.
