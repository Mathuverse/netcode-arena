# Netcode Arena

A browser arena game where the server decides everything, with client prediction, reconciliation, interpolation and lag compensation.

> Work in progress. Phase 1 of 6 (shared deterministic simulation) is done; the game is not playable yet.

## Status
| Phase | What | State |
|---|---|---|
| 1 | Deterministic simulation (C#) + TypeScript port of movement, proven identical by golden vectors | done |
| 2 | Server game loop, rooms, binary protocol, naive client | next |
| 3 | Prediction, reconciliation, interpolation, lag compensation, debug overlay | |
| 4 | Bots, rounds, art, sound, touch controls | |
| 5 | Headless load tester and measured numbers | |
| 6 | Container, homelab deployment, full README | |

## Run the tests
```bash
dotnet test                 # simulation, combat, determinism (10 000 ticks), golden vectors
cd web && npm ci && npm test   # TypeScript movement must match the C# one bit for bit
```

Licence: MIT.
