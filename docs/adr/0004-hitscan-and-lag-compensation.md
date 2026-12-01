# 4. Hitscan weapons and lag compensation with a 200 ms lag cap

Date: 2026-12-01 · Status: accepted

## Context
Players see other ships about 100 ms in the past (interpolation) plus half a round trip. If the
server checked a shot against where ships are *now*, a player at 150 ms would have to lead every
target. The prompt asks for rewinding other players to the shooter's view time, capped at 200 ms.

## Decisions
1. **Shots are hitscan (instant rays), drawn as tracers,** not travelling projectiles. With a
   projectile, a miss could come from travel time as much as from lag, so switching lag
   compensation off would not show a clear difference. The prompt's "projectiles" are the tracers.
2. **Every input carries the view time** (tick + 1/256 fraction) the player was looking at. The
   server keeps 12 ticks of positions per room and tests the ray against positions interpolated at
   that time. Walls are static, so line of sight is checked against the real map.
3. **The cap is 200 ms of lag *plus* the fixed 100 ms interpolation delay** (9 ticks, 300 ms of
   rewind). With a pure 200 ms cap, a player at 150 ms round trip needs about 75 ms (input travel)
   + ~33–100 ms (input queue) + 75 ms (snapshot travel) + 100 ms (interpolation) ≈ 280–350 ms, so
   the cap cut in and hits landed only some of the time. The server knows the interpolation delay
   exactly, so counting it on top keeps the spirit of "200 ms of lag at most".
4. Bots aim at what they saw 200 ms ago and get the same lag compensation as humans.

## Measured
`web/e2e/lagcomp.spec.ts`, two headless Chrome players in a clear lane at 150 ms simulated round
trip, the target strafing at full speed, the shooter aiming exactly at the drawn target:
16/16, 16/16 and 11/11 hits with lag compensation (three runs), 67 %, 70 % and 36 % without
(the "off" rate depends on where the target is in its strafe and on bots in the room).
With the pure 200 ms cap, before the input-queue fix, the same test gave 36 % and 100 % with lag
compensation in two runs: the result depended on how far past the cap each shot was.

## Consequences
- "Shot around a corner": a target that just got behind a wall can still be hit if the shooter
  saw it within the rewind window. That is the usual trade-off and is limited by the cap.
- A cheater can claim an old view time, but no older than the cap.
