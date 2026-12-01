// Original sound effects synthesised with the Web Audio API (no audio files). Muted by default.
type Sound = 'shoot' | 'hit' | 'hurt' | 'explode' | 'pickup' | 'round';

export class Sfx {
  private ctx: AudioContext | null = null;
  private master: GainNode | null = null;
  private noise: AudioBuffer | null = null;
  muted = true;

  setMuted(muted: boolean) {
    this.muted = muted;
    if (!muted && !this.ctx) {
      // Created on a user gesture (the toggle), as browsers require.
      this.ctx = new AudioContext();
      this.master = this.ctx.createGain();
      this.master.gain.value = 0.35;
      this.master.connect(this.ctx.destination);
      const len = this.ctx.sampleRate * 0.5;
      this.noise = this.ctx.createBuffer(1, len, this.ctx.sampleRate);
      const data = this.noise.getChannelData(0);
      for (let i = 0; i < len; i++) data[i] = Math.random() * 2 - 1;
    }
    if (!muted) void this.ctx?.resume();
  }

  play(sound: Sound) {
    const ctx = this.ctx;
    if (this.muted || !ctx || !this.master) return;
    const t = ctx.currentTime;
    switch (sound) {
      case 'shoot': this.tone('square', 880, 220, 0.08, 0.06, t); break;
      case 'hit': this.tone('triangle', 1400, 1100, 0.05, 0.08, t); break;
      case 'hurt': this.tone('sawtooth', 180, 70, 0.14, 0.08, t); break;
      case 'pickup': [523, 659, 784].forEach((f, i) => this.tone('sine', f, f, 0.07, 0.08, t + i * 0.06)); break;
      case 'round': [392, 523].forEach((f, i) => this.tone('triangle', f, f, 0.18, 0.08, t + i * 0.16)); break;
      case 'explode': {
        const src = ctx.createBufferSource();
        src.buffer = this.noise;
        const filter = ctx.createBiquadFilter();
        filter.type = 'lowpass';
        filter.frequency.setValueAtTime(1400, t);
        filter.frequency.exponentialRampToValueAtTime(80, t + 0.45);
        const g = ctx.createGain();
        g.gain.setValueAtTime(0.25, t);
        g.gain.exponentialRampToValueAtTime(0.001, t + 0.45);
        src.connect(filter).connect(g).connect(this.master);
        src.start(t);
        src.stop(t + 0.5);
        break;
      }
    }
  }

  private tone(type: OscillatorType, from: number, to: number, dur: number, vol: number, t: number) {
    const ctx = this.ctx!;
    const o = ctx.createOscillator();
    o.type = type;
    o.frequency.setValueAtTime(from, t);
    o.frequency.exponentialRampToValueAtTime(Math.max(20, to), t + dur);
    const g = ctx.createGain();
    g.gain.setValueAtTime(vol, t);
    g.gain.exponentialRampToValueAtTime(0.0001, t + dur);
    o.connect(g).connect(this.master!);
    o.start(t);
    o.stop(t + dur + 0.02);
  }
}
