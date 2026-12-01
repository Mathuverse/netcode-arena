// Mirror of src/Arena.Sim/SimConstants.cs (movement part). motion.test.ts checks these
// against the constants recorded in fixtures/golden/motion.json.
export const TICK_RATE = 30;
export const DT = 1 / TICK_RATE;
export const SHIP_RADIUS = 14;
export const ACCEL_PER_TICK = 90;
export const FRICTION = 0.86;
export const MAX_SPEED = 280;
export const MAX_SPEED_BOOST = 390;
export const STOP_SPEED = 0.5;
export const QUANTUM = 16;
export const STICK_MAX = 127;

// Server rules the client needs to know about.
export const FIRE_COOLDOWN_TICKS = 8;
export const SHOT_RANGE = 900;
export const MAX_REWIND_TICKS = 9; // 200 ms of network delay + 100 ms interpolation
export const MAX_HP = 100;
