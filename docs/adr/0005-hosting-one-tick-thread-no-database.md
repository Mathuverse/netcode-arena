# 5. One tick thread, no database, sleeping behind Sablier

Date: 2026-12-01 · Status: accepted

## Decisions
- **A dedicated thread steps every room at a fixed 30 Hz.** Rooms are only touched by that thread;
  connections talk to it through a command queue (join, leave) and per-player input queues. No
  locks in the simulation, and the tick time measured in `/metrics` is the real cost of a tick.
  The thread sleeps in whole milliseconds and only yields for the last fraction (no busy spin on
  the homelab's single CPU); the cost is up to ~1 ms of tick jitter.
- **No database.** Rooms, scores and names live in memory and vanish when the container sleeps.
  There is nothing worth keeping, and it saves a Postgres role, a volume and backups.
- **Thread-pool spinning off** (`System.Threading.ThreadPool.UnfairSemaphoreSpinLimit = 0`): the
  many tiny socket reads and writes kept workers spinning. Measured: 21.8 % → 7.7 % of a core at 8
  players, 81.5 % → 53.8 % at 200, same tick times and bandwidth (docs/perf).
- **Sablier and WebSockets.** Sablier extends a session only when an HTTP request passes its
  middleware; an open WebSocket is a single request. The client calls `/api/keepalive` every 60 s
  while a game is open, and the session lasts 15 minutes, so the container cannot fall asleep
  mid-game. The WebSocket and API routes use Sablier's blocking strategy (never the HTML waiting
  page), and the WebSocket route has no retry middleware around the upgrade.
- **Behind Cloudflare,** every request reaches the app from Traefik, so per-IP limits read
  `Cf-Connecting-IP` when `Arena:TrustCloudflareIpHeader` is set. That is only safe because
  Traefik listens on 127.0.0.1 and is reachable only through the tunnel.

## Consequences
- A container restart ends every game. Acceptable for a demo; a real service would drain rooms.
- One tick thread caps the server at one core for simulation; 200 players used 0.3 ms of each
  33 ms tick (p50), so there is a lot of room before that matters.
