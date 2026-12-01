# Netcode Arena

A browser arena game where the server decides everything, with client prediction, reconciliation, interpolation and lag compensation.

> Work in progress. Phases 1–3 of 6 are done: server-authoritative game with prediction, reconciliation, interpolation and lag compensation, each switchable in the `~` overlay. Bots, art and sound come next.

## Status
| Phase | What | State |
|---|---|---|
| 1 | Deterministic simulation (C#) + TypeScript port of movement, proven identical by golden vectors | done |
| 2 | Server game loop (30 Hz), rooms and private codes, binary protocol with delta snapshots, naive client | done |
| 3 | Prediction, reconciliation, interpolation, lag compensation, debug overlay | done |
| 4 | Bots, rounds, art, sound, touch controls | next |
| 5 | Headless load tester and measured numbers | |
| 6 | Container, homelab deployment, full README | |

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
