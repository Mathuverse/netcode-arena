# Netcode Arena

A browser arena game where the server decides everything, with client prediction, reconciliation, interpolation and lag compensation.

> Work in progress. Phases 1–5 of 6 are done: playable with bots, every netcode technique switchable in the `~` overlay, server load measured ([docs/perf](docs/perf/README.md)). Deployment comes next.

## Status
| Phase | What | State |
|---|---|---|
| 1 | Deterministic simulation (C#) + TypeScript port of movement, proven identical by golden vectors | done |
| 2 | Server game loop (30 Hz), rooms and private codes, binary protocol with delta snapshots, naive client | done |
| 3 | Prediction, reconciliation, interpolation, lag compensation, debug overlay | done |
| 4 | Bots, rounds, art, sound, touch controls | done |
| 5 | Headless load tester and measured numbers | done |
| 6 | Container, homelab deployment, full README | next |

## Run locally
```bash
dotnet run --project src/Arena.Server --urls http://localhost:5080   # game server
cd web && npm ci && npm run dev                                      # client on http://localhost:5173 (proxies /ws to the server)
```

## Run the tests
```bash
dotnet test                 # simulation, determinism, protocol, server integration (real WebSockets)
cd web && npm ci && npm test   # TS movement and protocol must match the C# bytes and doubles exactly
```

Licence: MIT.
