import type { ArenaMap } from './map';

/** Distance along a unit ray to the nearest wall, capped at maxDist (cosmetic: the server decides hits). */
export function rayWalls(map: ArenaMap, ox: number, oy: number, dx: number, dy: number, maxDist: number): number {
  let best = maxDist;
  for (const [minX, minY, maxX, maxY] of map.walls) {
    let tmin = 0;
    let tmax = Infinity;
    let ok = true;
    for (const [o, d, lo, hi] of [[ox, dx, minX, maxX], [oy, dy, minY, maxY]] as const) {
      if (d === 0) {
        if (o < lo || o > hi) { ok = false; break; }
        continue;
      }
      let t1 = (lo - o) / d;
      let t2 = (hi - o) / d;
      if (t1 > t2) [t1, t2] = [t2, t1];
      tmin = Math.max(tmin, t1);
      tmax = Math.min(tmax, t2);
      if (tmin > tmax) { ok = false; break; }
    }
    if (ok && tmin < best) best = tmin;
  }
  return best;
}
