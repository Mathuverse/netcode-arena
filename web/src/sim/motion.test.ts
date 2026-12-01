import { readFileSync } from 'node:fs';
import { describe, expect, it } from 'vitest';
import * as C from './constants';
import { MAP } from './map';
import { stepMotion, type MotionState } from './motion';

interface Golden {
  constants: Record<string, number>;
  cases: { start: number[]; inputs: [number, number][]; states: number[][] }[];
}

const golden: Golden = JSON.parse(
  readFileSync(new URL('../../../fixtures/golden/motion.json', import.meta.url), 'utf8'),
);

describe('TypeScript motion port', () => {
  it('uses the same constants as the server', () => {
    expect({
      tickRate: C.TICK_RATE,
      shipRadius: C.SHIP_RADIUS,
      accelPerTick: C.ACCEL_PER_TICK,
      friction: C.FRICTION,
      maxSpeed: C.MAX_SPEED,
      maxSpeedBoost: C.MAX_SPEED_BOOST,
      stopSpeed: C.STOP_SPEED,
      quantum: C.QUANTUM,
      stickMax: C.STICK_MAX,
    }).toEqual(golden.constants);
  });

  it.each(golden.cases.map((c, i) => [i, c] as const))('replays case %i bit for bit', (_i, c) => {
    const [x, y, vx, vy, boostTicks] = c.start as [number, number, number, number, number];
    const m: MotionState = { x, y, vx, vy, boostTicks };
    c.inputs.forEach(([mx, my], t) => {
      stepMotion(m, mx, my, MAP);
      const want = c.states[t]!;
      // Object.is distinguishes 0 from -0 too: stricter than ===.
      const same = [m.x, m.y, m.vx, m.vy, m.boostTicks].every((v, k) => Object.is(v, want[k]));
      if (!same) {
        throw new Error(`tick ${t}: got ${JSON.stringify([m.x, m.y, m.vx, m.vy, m.boostTicks])}, want ${JSON.stringify(want)}`);
      }
    });
  });
});
