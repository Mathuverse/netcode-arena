import { Graph } from './graph';

export interface NetcodeSettings {
  rttMs: number;
  jitterMs: number;
  lossPct: number;
  prediction: boolean;
  reconciliation: boolean;
  interpolation: boolean;
  lagCompensation: boolean;
  ghosts: boolean;
}

export const DEFAULT_SETTINGS: NetcodeSettings = {
  rttMs: 0, jitterMs: 0, lossPct: 0,
  prediction: true, reconciliation: true, interpolation: true, lagCompensation: true, ghosts: false,
};

const KEY = 'arena.netcode';

export interface OverlayStats {
  rtt: number;
  tickMs: number;
  snapBytes: number;
  unacked: number;
  rows: [string, string][];
}

const $ = <T extends HTMLElement>(id: string) => document.getElementById(id) as T;

/** The `~` panel: network sliders, technique toggles, ghosts, graphs. */
export class Overlay {
  settings: NetcodeSettings;
  onChange?: (s: NetcodeSettings, changed: keyof NetcodeSettings | 'preset') => void;
  private readonly root = $('overlay');
  private readonly graphs: Record<'rtt' | 'tick' | 'snap' | 'unacked', Graph>;
  private lastDraw = 0;

  constructor() {
    let saved: Partial<NetcodeSettings> = {};
    try { saved = JSON.parse(localStorage.getItem(KEY) ?? '{}'); } catch { /* ignore */ }
    this.settings = { ...DEFAULT_SETTINGS, ...saved };

    const g = (name: string) => this.root.querySelector<HTMLCanvasElement>(`canvas[data-graph="${name}"]`)!;
    this.graphs = {
      rtt: new Graph(g('rtt'), 'RTT', 'ms', 50),
      tick: new Graph(g('tick'), 'Server tick', 'ms', 1),
      snap: new Graph(g('snap'), 'Snapshot', 'B', 100),
      unacked: new Graph(g('unacked'), 'Unacked inputs', '', 5),
    };

    const sliders: [string, keyof NetcodeSettings, string][] = [['o-rtt', 'rttMs', 'ms'], ['o-jitter', 'jitterMs', 'ms'], ['o-loss', 'lossPct', '%']];
    for (const [id, key, unit] of sliders) {
      const input = $<HTMLInputElement>(id);
      input.addEventListener('input', () => {
        (this.settings[key] as number) = Number(input.value);
        $(`${id}-v`).textContent = `${input.value} ${unit}`;
        this.changed(key);
      });
    }

    const toggles: [string, keyof NetcodeSettings][] = [
      ['o-prediction', 'prediction'], ['o-reconciliation', 'reconciliation'], ['o-interpolation', 'interpolation'],
      ['o-lagcomp', 'lagCompensation'], ['o-ghosts', 'ghosts'],
    ];
    for (const [id, key] of toggles) {
      const input = $<HTMLInputElement>(id);
      input.addEventListener('change', () => {
        (this.settings[key] as boolean) = input.checked;
        this.changed(key);
      });
    }

    this.root.querySelectorAll<HTMLButtonElement>('[data-preset]').forEach((b) => b.addEventListener('click', () => {
      const p = b.dataset.preset;
      const all = p === 'on';
      this.settings = p === 'reset'
        ? { ...DEFAULT_SETTINGS }
        : { rttMs: 150, jitterMs: 10, lossPct: 2, prediction: all, reconciliation: all, interpolation: all, lagCompensation: all, ghosts: true };
      this.syncInputs();
      this.changed('preset');
    }));

    $('overlay-close').addEventListener('click', () => this.toggle(false));
    $('overlay-open').addEventListener('click', () => this.toggle());
    window.addEventListener('keydown', (e) => {
      if (e.code === 'Backquote' && !(e.target instanceof HTMLInputElement && e.target.type === 'text')) {
        e.preventDefault();
        this.toggle();
      }
    });
    this.syncInputs();
  }

  toggle(open = this.root.hidden) {
    this.root.hidden = !open;
  }

  private changed(key: keyof NetcodeSettings | 'preset') {
    localStorage.setItem(KEY, JSON.stringify(this.settings));
    $('ghost-legend').hidden = !this.settings.ghosts;
    this.onChange?.(this.settings, key);
  }

  private syncInputs() {
    const s = this.settings;
    const set = (id: string, v: number, unit: string) => { $<HTMLInputElement>(id).value = String(v); $(`${id}-v`).textContent = `${v} ${unit}`; };
    set('o-rtt', s.rttMs, 'ms');
    set('o-jitter', s.jitterMs, 'ms');
    set('o-loss', s.lossPct, '%');
    $<HTMLInputElement>('o-prediction').checked = s.prediction;
    $<HTMLInputElement>('o-reconciliation').checked = s.reconciliation;
    $<HTMLInputElement>('o-interpolation').checked = s.interpolation;
    $<HTMLInputElement>('o-lagcomp').checked = s.lagCompensation;
    $<HTMLInputElement>('o-ghosts').checked = s.ghosts;
    $('ghost-legend').hidden = !s.ghosts;
  }

  /** Called every client tick with fresh numbers; redraws at most 10 times a second. */
  sample(stats: OverlayStats, now: number) {
    this.graphs.rtt.push(stats.rtt);
    this.graphs.tick.push(stats.tickMs);
    this.graphs.snap.push(stats.snapBytes);
    this.graphs.unacked.push(stats.unacked);
    if (this.root.hidden || now - this.lastDraw < 100) return;
    this.lastDraw = now;
    for (const g of Object.values(this.graphs)) g.draw();
    const dl = $('o-stats');
    dl.replaceChildren(...stats.rows.flatMap(([k, v]) => {
      const dt = document.createElement('dt');
      dt.textContent = k;
      const dd = document.createElement('dd');
      dd.textContent = v;
      return [dt, dd];
    }));
  }
}
