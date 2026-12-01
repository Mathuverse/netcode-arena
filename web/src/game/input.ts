// Keyboard + mouse. Touch sticks are added in phase 4.
export class InputState {
  private readonly keys = new Set<string>();
  mouseX = 0;
  mouseY = 0;
  firing = false;
  enabled = false;

  constructor(target: HTMLElement) {
    window.addEventListener('keydown', (e) => {
      if (!this.enabled || e.target instanceof HTMLInputElement) return;
      if (['KeyW', 'KeyA', 'KeyS', 'KeyD', 'ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight', 'Space'].includes(e.code)) e.preventDefault();
      this.keys.add(e.code);
    });
    window.addEventListener('keyup', (e) => this.keys.delete(e.code));
    window.addEventListener('blur', () => { this.keys.clear(); this.firing = false; });
    target.addEventListener('pointermove', (e) => { this.mouseX = e.clientX; this.mouseY = e.clientY; });
    target.addEventListener('pointerdown', (e) => {
      if (e.pointerType === 'mouse' && e.button !== 0) return;
      this.mouseX = e.clientX;
      this.mouseY = e.clientY;
      this.firing = true;
    });
    window.addEventListener('pointerup', () => { this.firing = false; });
    target.addEventListener('contextmenu', (e) => e.preventDefault());
  }

  /** Stick in [-127, 127] per axis; keys give full deflection (the sim normalises diagonals). */
  move(): [number, number] {
    if (!this.enabled) return [0, 0];
    const k = this.keys;
    const x = (k.has('KeyD') || k.has('ArrowRight') ? 1 : 0) - (k.has('KeyA') || k.has('ArrowLeft') ? 1 : 0);
    const y = (k.has('KeyS') || k.has('ArrowDown') ? 1 : 0) - (k.has('KeyW') || k.has('ArrowUp') ? 1 : 0);
    return [x * 127, y * 127];
  }

  fire(): boolean {
    return this.enabled && (this.firing || this.keys.has('Space'));
  }
}

/** Aim vector as int16s (the sim normalises it; no angles on the wire). */
export function aimVector(dx: number, dy: number): [number, number] {
  const m = Math.max(Math.abs(dx), Math.abs(dy));
  if (m < 1e-6) return [0, 0];
  return [Math.round((dx / m) * 30000), Math.round((dy / m) * 30000)];
}
