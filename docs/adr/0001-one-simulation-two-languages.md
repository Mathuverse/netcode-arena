# 1. One simulation, two languages, checked by golden vectors

Date: 2026-12-01 · Status: accepted

## Context
The server is the authority, but client-side prediction only works if the browser can run the
same movement code and get the same answer. If the two disagree, every reconciliation shows a
small snap, and the "prediction" toggle in the debug overlay would demonstrate noise, not netcode.

## Options
1. **Run the C# simulation in the browser** (.NET WebAssembly). One source of truth, but a
   multi-megabyte runtime download and a slow start inside the portfolio's iframe.
2. **Write the simulation once in TypeScript** and run it on the server with a JS engine.
   Gives up the .NET server the project is meant to show.
3. **C# simulation, TypeScript port of the predicted part only, proven identical by tests.**

## Decision
Option 3. Only ship movement and wall collision are predicted, about 100 lines. Both versions:
- use IEEE-754 doubles and only `+ - * /`, `sqrt` and `floor`, which are correctly rounded in
  both runtimes, in the same order (no trigonometry: aim is an integer vector, not an angle);
- snap position and velocity to a 1/16 grid with `floor(v * 16 + 0.5) / 16` at the end of each
  tick (not `Math.Round`, which is banker's rounding in .NET and half-up in JavaScript). The grid
  also makes the int16 wire encoding lossless, so the client rewinds to exactly the server state.

`GoldenVectorTests` writes 16 input sequences × 300 ticks and the resulting states to
`fixtures/golden/motion.json`; `web/src/sim/motion.test.ts` replays them and requires every
double to match with `Object.is`. A one-ulp change to the friction constant fails 6 of the 16 cases.

## Consequences
- Changing movement means changing two files and regenerating the fixture (`UPDATE_GOLDEN=1 dotnet test`).
- Combat, pickups and rounds stay server-only, so they can use anything .NET offers.
- Ships do not collide with each other: other ships' positions are not known exactly on the
  client, so ship-to-ship pushing would cause constant mispredictions.
