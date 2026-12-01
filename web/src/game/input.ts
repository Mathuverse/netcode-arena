// Keyboard + mouse, and twin virtual sticks on touch screens (left: move, right: aim and fire).

const STICK_RADIUS = 56; // CSS px for full deflection

interface Stick { id: number; ox: number; oy: number; x: number; y: number }

export class InputState {
  private readonly keys = new Set<string>();
  private moveStick: Stick | null = null;
  private aimStick: Stick | null = null;
  mouseX = 0;
  mouseY = 0;
  firing = false;
  enabled = false;
  touchUsed = false;
  onSticks?: (move: Stick | null, aim: Stick | null) => void;

  constructor(target: HTMLElement) {
    window.addEventListener('keydown', (e) => {
      if (!this.enabled || e.target instanceof HTMLInputElement) return;
      if (['KeyW', 'KeyA', 'KeyS', 'KeyD', 'ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight', 'Space'].includes(e.code)) e.preventDefault();
      this.keys.add(e.code);
    });
    window.addEventListener('keyup', (e) => this.keys.delete(e.code));
    window.addEventListener('blur', () => { this.keys.clear(); this.firing = false; });

    target.addEventListener('pointermove', (e) => {
      if (e.pointerType === 'touch') return this.touchMove(e);
      this.mouseX = e.clientX;
      this.mouseY = e.clientY;
    });
    target.addEventListener('pointerdown', (e) => {
      if (e.pointerType === 'touch') return this.touchStart(e);
      if (e.button !== 0) return;
      this.mouseX = e.clientX;
      this.mouseY = e.clientY;
      this.firing = true;
    });
    const up = (e: PointerEvent) => {
      if (e.pointerType === 'touch') return this.touchEnd(e);
      this.firing = false;
    };
    window.addEventListener('pointerup', up);
    window.addEventListener('pointercancel', up);
    target.addEventListener('contextmenu', (e) => e.preventDefault());
  }

  private touchStart(e: PointerEvent) {
    this.touchUsed = true;
    const s: Stick = { id: e.pointerId, ox: e.clientX, oy: e.clientY, x: e.clientX, y: e.clientY };
    if (e.clientX < window.innerWidth / 2) { if (!this.moveStick) this.moveStick = s; }
    else if (!this.aimStick) this.aimStick = s;
    this.onSticks?.(this.moveStick, this.aimStick);
  }

  private touchMove(e: PointerEvent) {
    for (const s of [this.moveStick, this.aimStick]) {
      if (s?.id === e.pointerId) { s.x = e.clientX; s.y = e.clientY; }
    }
    this.onSticks?.(this.moveStick, this.aimStick);
  }

  private touchEnd(e: PointerEvent) {
    if (this.moveStick?.id === e.pointerId) this.moveStick = null;
    if (this.aimStick?.id === e.pointerId) this.aimStick = null;
    this.onSticks?.(this.moveStick, this.aimStick);
  }

  private static deflection(s: Stick): [number, number, number] {
    const dx = s.x - s.ox;
    const dy = s.y - s.oy;
    const d = Math.hypot(dx, dy);
    const k = Math.min(1, d / STICK_RADIUS);
    return d < 1 ? [0, 0, 0] : [(dx / d) * k, (dy / d) * k, k];
  }

  /** Stick in [-127, 127] per axis; keys give full deflection (the sim normalises diagonals). */
  move(): [number, number] {
    if (!this.enabled) return [0, 0];
    if (this.moveStick) {
      const [x, y, k] = InputState.deflection(this.moveStick);
      return k < 0.15 ? [0, 0] : [Math.round(x * 127), Math.round(y * 127)];
    }
    const k = this.keys;
    const x = (k.has('KeyD') || k.has('ArrowRight') ? 1 : 0) - (k.has('KeyA') || k.has('ArrowLeft') ? 1 : 0);
    const y = (k.has('KeyS') || k.has('ArrowDown') ? 1 : 0) - (k.has('KeyW') || k.has('ArrowUp') ? 1 : 0);
    return [x * 127, y * 127];
  }

  /** Aim direction from the right stick, or null to aim with the mouse. */
  stickAim(): [number, number] | null {
    if (!this.aimStick) return null;
    const [x, y, k] = InputState.deflection(this.aimStick);
    return k < 0.2 ? null : [x, y];
  }

  fire(): boolean {
    if (!this.enabled) return false;
    if (this.aimStick) return InputState.deflection(this.aimStick)[2] > 0.5;
    return this.firing || this.keys.has('Space');
  }
}

/** Aim vector as int16s (the sim normalises it; no angles on the wire). */
export function aimVector(dx: number, dy: number): [number, number] {
  const m = Math.max(Math.abs(dx), Math.abs(dy));
  if (m < 1e-6) return [0, 0];
  return [Math.round((dx / m) * 30000), Math.round((dy / m) * 30000)];
}
