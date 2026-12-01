/** A small rolling line graph on a canvas (last N samples, auto-scaled with a floor). */
export class Graph {
  private readonly values: number[] = [];
  private readonly ctx: CanvasRenderingContext2D;

  constructor(
    private readonly canvas: HTMLCanvasElement,
    private readonly label: string,
    private readonly unit: string,
    private readonly minMax: number,
    private readonly size = 150,
  ) {
    this.ctx = canvas.getContext('2d')!;
  }

  push(v: number) {
    this.values.push(v);
    if (this.values.length > this.size) this.values.shift();
  }

  draw() {
    const { ctx, canvas } = this;
    const w = canvas.width;
    const h = canvas.height;
    ctx.clearRect(0, 0, w, h);
    const max = Math.max(this.minMax, ...this.values) * 1.1;
    ctx.strokeStyle = '#2de2ff';
    ctx.lineWidth = 1.5;
    ctx.beginPath();
    this.values.forEach((v, i) => {
      const x = (i / (this.size - 1)) * w;
      const y = h - 2 - (v / max) * (h - 14);
      if (i === 0) ctx.moveTo(x, y); else ctx.lineTo(x, y);
    });
    ctx.stroke();
    const last = this.values[this.values.length - 1] ?? 0;
    ctx.fillStyle = '#9fb0c8';
    ctx.font = '11px "JetBrains Mono", monospace';
    ctx.fillText(this.label, 4, 11);
    ctx.textAlign = 'right';
    ctx.fillStyle = '#e8f0ff';
    ctx.fillText(`${last.toFixed(last < 10 ? 1 : 0)} ${this.unit}`, w - 4, 11);
    ctx.textAlign = 'left';
    this.canvas.setAttribute('aria-label', `${this.label}: ${last.toFixed(1)} ${this.unit}`);
  }
}
