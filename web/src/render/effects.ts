// Particles and screen shake. Shake is off, and particles fewer, under prefers-reduced-motion.
interface Particle { x: number; y: number; vx: number; vy: number; life: number; max: number; color: string; size: number }

export const reducedMotion = () => window.matchMedia('(prefers-reduced-motion: reduce)').matches;

export class Effects {
  private particles: Particle[] = [];
  private shake = 0;
  flash = 0; // red damage flash, 0..1

  burst(x: number, y: number, color: string, count: number, speed: number, size = 2) {
    const n = reducedMotion() ? Math.ceil(count / 3) : count;
    for (let i = 0; i < n; i++) {
      const a = Math.random() * Math.PI * 2;
      const v = speed * (0.3 + Math.random() * 0.7);
      const max = 0.25 + Math.random() * 0.45;
      this.particles.push({ x, y, vx: Math.cos(a) * v, vy: Math.sin(a) * v, life: max, max, color, size: size * (0.6 + Math.random() * 0.8) });
    }
    if (this.particles.length > 600) this.particles.splice(0, this.particles.length - 600);
  }

  explosion(x: number, y: number, color: string) {
    this.burst(x, y, color, 36, 260, 3);
    this.burst(x, y, '#ff3b5c', 14, 160, 2);
  }

  addShake(amount: number) {
    if (!reducedMotion()) this.shake = Math.min(14, this.shake + amount);
  }

  update(dt: number) {
    for (const p of this.particles) {
      p.x += p.vx * dt;
      p.y += p.vy * dt;
      p.vx *= 0.92;
      p.vy *= 0.92;
      p.life -= dt;
    }
    this.particles = this.particles.filter((p) => p.life > 0);
    this.shake *= Math.exp(-dt * 10);
    this.flash = Math.max(0, this.flash - dt * 3);
  }

  shakeOffset(): [number, number] {
    if (this.shake < 0.2) return [0, 0];
    return [(Math.random() * 2 - 1) * this.shake, (Math.random() * 2 - 1) * this.shake];
  }

  draw(ctx: CanvasRenderingContext2D) {
    for (const p of this.particles) {
      ctx.globalAlpha = Math.max(0, p.life / p.max);
      ctx.fillStyle = p.color;
      ctx.fillRect(p.x - p.size / 2, p.y - p.size / 2, p.size, p.size);
    }
    ctx.globalAlpha = 1;
  }
}
