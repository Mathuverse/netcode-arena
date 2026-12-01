import { MAX_HP, SHIP_RADIUS } from '../sim/constants';
import { MAP } from '../sim/map';
import { EntityFlags } from '../net/protocol';
import type { ShotFx } from '../game/session';
import { reducedMotion, type Effects } from './effects';

export const SHIP_COLORS = ['#2de2ff', '#8b5cff', '#ffd166', '#7cf29a', '#ff8ad8', '#f4f4f4', '#ff9f43', '#5ab0ff'];

export interface ShipView {
  slot: number;
  x: number;
  y: number;
  aim: number; // radians
  hp: number;
  shield: number;
  flags: number;
  name: string;
  me: boolean;
}

export interface Ghost { x: number; y: number; color: string; label: string }

export interface Scene {
  camX: number;
  camY: number;
  ships: ShipView[];
  pickupMask: number;
  shots: ShotFx[];
  ghosts: Ghost[];
  now: number;
  fx?: Effects;
}

/** View size in world units: the camera shows about 1200 × 750 of the 1600 × 1000 arena. */
const VIEW_W = 1200;
const VIEW_H = 750;

export class Renderer {
  private readonly ctx: CanvasRenderingContext2D;
  private scale = 1;
  private dpr = 1;

  constructor(private readonly canvas: HTMLCanvasElement) {
    this.ctx = canvas.getContext('2d', { alpha: false })!;
    this.resize();
    window.addEventListener('resize', () => this.resize());
  }

  private resize() {
    this.dpr = Math.min(window.devicePixelRatio || 1, 2);
    this.canvas.width = Math.round(window.innerWidth * this.dpr);
    this.canvas.height = Math.round(window.innerHeight * this.dpr);
    const w = window.innerWidth;
    const h = window.innerHeight;
    // Landscape: about 1200 × 750 world units. Portrait phones: 700 units across the narrow side.
    this.scale = h > w ? w / 700 : Math.min(w / VIEW_W, h / VIEW_H);
  }

  /** Screen (CSS px) to world, for aiming. */
  screenToWorld(sx: number, sy: number, camX: number, camY: number): [number, number] {
    return [camX + (sx - window.innerWidth / 2) / this.scale, camY + (sy - window.innerHeight / 2) / this.scale];
  }

  draw(scene: Scene) {
    const { ctx } = this;
    const w = this.canvas.width;
    const h = this.canvas.height;
    ctx.setTransform(1, 0, 0, 1, 0, 0);
    ctx.fillStyle = '#050608';
    ctx.fillRect(0, 0, w, h);

    const s = this.scale * this.dpr;
    const [shx, shy] = scene.fx?.shakeOffset() ?? [0, 0];
    ctx.setTransform(s, 0, 0, s, w / 2 - (scene.camX + shx) * s, h / 2 - (scene.camY + shy) * s);

    this.drawFloor();
    this.drawPickups(scene);
    this.drawWalls();
    for (const g of scene.ghosts) this.drawGhost(g);
    for (const ship of scene.ships) this.drawShip(ship, scene.now);
    this.drawShots(scene);
    scene.fx?.draw(ctx);

    if (scene.fx && scene.fx.flash > 0) {
      ctx.setTransform(1, 0, 0, 1, 0, 0);
      const g = ctx.createRadialGradient(w / 2, h / 2, Math.min(w, h) * 0.3, w / 2, h / 2, Math.max(w, h) * 0.7);
      g.addColorStop(0, 'rgba(255, 59, 92, 0)');
      g.addColorStop(1, `rgba(255, 59, 92, ${0.35 * scene.fx.flash})`);
      ctx.fillStyle = g;
      ctx.fillRect(0, 0, w, h);
    }
  }

  private drawFloor() {
    const { ctx } = this;
    ctx.fillStyle = '#070a0f';
    ctx.fillRect(0, 0, MAP.width, MAP.height);
    ctx.strokeStyle = 'rgba(45, 226, 255, 0.06)';
    ctx.lineWidth = 1;
    ctx.beginPath();
    for (let x = 0; x <= MAP.width; x += 50) { ctx.moveTo(x, 0); ctx.lineTo(x, MAP.height); }
    for (let y = 0; y <= MAP.height; y += 50) { ctx.moveTo(0, y); ctx.lineTo(MAP.width, y); }
    ctx.stroke();
    ctx.strokeStyle = 'rgba(45, 226, 255, 0.5)';
    ctx.lineWidth = 2;
    ctx.strokeRect(0, 0, MAP.width, MAP.height);
  }

  private drawWalls() {
    const { ctx } = this;
    for (const [x0, y0, x1, y1] of MAP.walls) {
      // Outer walls sit outside the arena; the floor border draws them.
      if (x1 <= 0 || y1 <= 0 || x0 >= MAP.width || y0 >= MAP.height) continue;
      ctx.fillStyle = '#0c1824';
      ctx.fillRect(x0, y0, x1 - x0, y1 - y0);
      ctx.strokeStyle = 'rgba(45, 226, 255, 0.55)';
      ctx.lineWidth = 1.5;
      ctx.strokeRect(x0, y0, x1 - x0, y1 - y0);
    }
  }

  private drawPickups(scene: Scene) {
    const { ctx } = this;
    MAP.pickups.forEach((p, k) => {
      const on = (scene.pickupMask & (1 << k)) !== 0;
      ctx.save();
      ctx.translate(p.x, p.y);
      ctx.globalAlpha = on ? 1 : 0.15;
      if (on) {
        ctx.shadowColor = p.kind === 'shield' ? '#8b5cff' : '#ffd166';
        ctx.shadowBlur = reducedMotion() ? 8 : 8 + 6 * Math.sin(scene.now / 300 + k);
      }
      ctx.strokeStyle = p.kind === 'shield' ? '#8b5cff' : '#ffd166';
      ctx.lineWidth = 2;
      ctx.beginPath();
      if (p.kind === 'shield') {
        for (let i = 0; i < 6; i++) {
          const a = (Math.PI / 3) * i + Math.PI / 6;
          ctx.lineTo(Math.cos(a) * 14, Math.sin(a) * 14);
        }
        ctx.closePath();
      } else {
        for (const dx of [-6, 2]) { ctx.moveTo(dx - 4, -8); ctx.lineTo(dx + 4, 0); ctx.lineTo(dx - 4, 8); }
      }
      ctx.stroke();
      ctx.restore();
    });
  }

  private drawShip(ship: ShipView, now: number) {
    if (!(ship.flags & EntityFlags.Alive)) return;
    const { ctx } = this;
    const color = ship.me ? SHIP_COLORS[0]! : SHIP_COLORS[1 + (ship.slot % 7)]!;
    ctx.save();
    ctx.translate(ship.x, ship.y);

    if (ship.flags & EntityFlags.Protected) {
      ctx.globalAlpha = reducedMotion() ? 0.5 : 0.4 + 0.3 * Math.sin(now / 80);
    }
    if (ship.flags & EntityFlags.Shielded) {
      ctx.strokeStyle = 'rgba(139, 92, 255, 0.8)';
      ctx.lineWidth = 2;
      ctx.beginPath();
      ctx.arc(0, 0, SHIP_RADIUS + 6, 0, Math.PI * 2);
      ctx.stroke();
    }

    ctx.save();
    ctx.rotate(ship.aim);
    ctx.fillStyle = color;
    ctx.beginPath();
    ctx.moveTo(SHIP_RADIUS + 4, 0);
    ctx.lineTo(-SHIP_RADIUS + 2, SHIP_RADIUS - 2);
    ctx.lineTo(-SHIP_RADIUS + 7, 0);
    ctx.lineTo(-SHIP_RADIUS + 2, -SHIP_RADIUS + 2);
    ctx.closePath();
    ctx.fill();
    if (ship.flags & EntityFlags.Boosted) {
      ctx.strokeStyle = '#ffd166';
      ctx.lineWidth = 2;
      ctx.beginPath();
      ctx.moveTo(-SHIP_RADIUS + 2, 0);
      ctx.lineTo(-SHIP_RADIUS - 10, 0);
      ctx.stroke();
    }
    ctx.restore();

    ctx.globalAlpha = 1;
    ctx.font = '11px "JetBrains Mono", monospace';
    ctx.textAlign = 'center';
    ctx.fillStyle = 'rgba(232, 240, 255, 0.85)';
    ctx.fillText(ship.name, 0, -SHIP_RADIUS - 16);
    const bw = 30;
    ctx.fillStyle = 'rgba(255,255,255,0.12)';
    ctx.fillRect(-bw / 2, -SHIP_RADIUS - 11, bw, 3);
    ctx.fillStyle = ship.hp > 25 ? color : '#ff3b5c';
    ctx.fillRect(-bw / 2, -SHIP_RADIUS - 11, (bw * ship.hp) / MAX_HP, 3);
    ctx.restore();
  }

  private drawGhost(g: Ghost) {
    const { ctx } = this;
    ctx.save();
    ctx.strokeStyle = g.color;
    ctx.setLineDash([4, 3]);
    ctx.lineWidth = 1.5;
    ctx.beginPath();
    ctx.arc(g.x, g.y, SHIP_RADIUS, 0, Math.PI * 2);
    ctx.stroke();
    ctx.restore();
  }

  private drawShots(scene: Scene) {
    const { ctx } = this;
    const life = 160;
    for (let i = scene.shots.length - 1; i >= 0; i--) {
      const s = scene.shots[i]!;
      const age = scene.now - s.at;
      if (age > life) { scene.shots.splice(i, 1); continue; }
      const a = 1 - age / life;
      if (s.line !== false) {
        ctx.strokeStyle = `rgba(232, 240, 255, ${a})`;
        ctx.lineWidth = 2;
        ctx.beginPath();
        ctx.moveTo(s.x0, s.y0);
        ctx.lineTo(s.x1, s.y1);
        ctx.stroke();
      }
      if (s.hit) {
        ctx.fillStyle = `rgba(255, 59, 92, ${a})`;
        ctx.beginPath();
        ctx.arc(s.x1, s.y1, 6 + 10 * (1 - a), 0, Math.PI * 2);
        ctx.fill();
      }
    }
  }
}
