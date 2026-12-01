import mapJson from '../../../shared/map.json';

export type Wall = readonly [minX: number, minY: number, maxX: number, maxY: number];

export interface ArenaMap {
  name: string;
  width: number;
  height: number;
  walls: readonly Wall[];
  spawns: readonly (readonly [number, number])[];
  pickups: readonly { kind: 'shield' | 'speed'; x: number; y: number }[];
}

export const MAP: ArenaMap = mapJson as unknown as ArenaMap;
