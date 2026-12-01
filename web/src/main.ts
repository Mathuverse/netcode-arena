import './styles.css';
import { JoinMode } from './net/protocol';
import { GameSession } from './game/session';
import { Game } from './game/game';
import { InputState } from './game/input';
import { Renderer } from './render/renderer';
import { Hud } from './ui/hud';
import { Overlay } from './ui/overlay';
import { Sfx } from './audio/sfx';

const canvas = document.querySelector<HTMLCanvasElement>('#game')!;
const menu = document.querySelector<HTMLElement>('#menu')!;
const form = document.querySelector<HTMLFormElement>('#menu-form')!;
const nameInput = document.querySelector<HTMLInputElement>('#name')!;
const codeInput = document.querySelector<HTMLInputElement>('#code')!;
const menuError = document.querySelector<HTMLElement>('#menu-error')!;

const renderer = new Renderer(canvas);
const input = new InputState(canvas);
const hud = new Hud();
const overlay = new Overlay();
const sfx = new Sfx();
const soundBtn = document.querySelector<HTMLButtonElement>('#sound')!;
const toggleSound = () => {
  sfx.setMuted(!sfx.muted);
  soundBtn.textContent = sfx.muted ? 'Sound off' : 'Sound on';
  soundBtn.setAttribute('aria-pressed', String(!sfx.muted));
};
soundBtn.addEventListener('click', toggleSound);

// Touch sticks follow the thumbs.
const stickEls = { move: document.querySelector<HTMLElement>('#stick-move')!, aim: document.querySelector<HTMLElement>('#stick-aim')! };
input.onSticks = (move, aim) => {
  for (const [el, s] of [[stickEls.move, move], [stickEls.aim, aim]] as const) {
    el.hidden = !s;
    if (!s) continue;
    el.style.left = `${s.ox}px`;
    el.style.top = `${s.oy}px`;
    const dx = s.x - s.ox;
    const dy = s.y - s.oy;
    const d = Math.hypot(dx, dy);
    const k = d > 56 ? 56 / d : 1;
    (el.firstElementChild as HTMLElement).style.transform = `translate(${dx * k}px, ${dy * k}px)`;
  }
};

nameInput.value = localStorage.getItem('arena.name') ?? '';
const params = new URLSearchParams(location.search);
if (params.get('room')) codeInput.value = params.get('room')!.toUpperCase();

let game: Game | null = null;
let lastFrame = performance.now();

overlay.onChange = (s) => game?.applySettings(s);

form.addEventListener('submit', async (e) => {
  e.preventDefault();
  const action = (e.submitter as HTMLButtonElement | null)?.value ?? 'quick';
  const name = nameInput.value.trim() || 'Pilot';
  localStorage.setItem('arena.name', name);
  const code = codeInput.value.trim().toUpperCase();
  if (action === 'join' && !/^[A-Z]{4}$/.test(code)) {
    menuError.textContent = 'Room codes are 4 letters.';
    codeInput.focus();
    return;
  }

  const mode = action === 'create' ? JoinMode.CreatePrivate : action === 'join' ? JoinMode.JoinPrivate : JoinMode.QuickPlay;
  menuError.textContent = '';
  form.querySelectorAll('button').forEach((b) => (b.disabled = true));
  const s = new GameSession();
  try {
    await s.connect(mode, code, name, overlay.settings.lagCompensation);
    start(s);
  } catch (err) {
    menuError.textContent = (err as Error).message;
  } finally {
    form.querySelectorAll('button').forEach((b) => (b.disabled = false));
  }
});

function start(s: GameSession) {
  s.onClose = (reason) => stop(reason);
  game = new Game(s, renderer, input, overlay, hud, sfx);
  menu.hidden = true;
  input.enabled = true;
  hud.show(s);
  canvas.focus();
}

function stop(reason = '') {
  game?.stop();
  game?.session.close();
  game = null;
  input.enabled = false;
  hud.hide();
  menu.hidden = false;
  menuError.textContent = reason;
  nameInput.focus();
}

window.addEventListener('keydown', (e) => {
  if (e.code === 'Escape' && game) stop();
  if (e.code === 'KeyM' && game && !(e.target instanceof HTMLInputElement && e.target.type === 'text')) toggleSound();
});

document.addEventListener('visibilitychange', () => {
  // A hidden tab stops ticking; send one neutral input so the ship does not keep drifting.
  const s = game?.session;
  if (document.hidden && s?.latest) s.sendInput(0, 0, 0, 0, false, s.latest.tick, 0);
});

function frame(now: number) {
  const dt = Math.min((now - lastFrame) / 1000, 0.25);
  lastFrame = now;
  if (game?.session.latest) game.frame(now, dt);
  else renderer.draw({ camX: 800, camY: 500, ships: [], pickupMask: 0, shots: [], ghosts: [], now });
  requestAnimationFrame(frame);
}

requestAnimationFrame(frame);

// Dev builds, or ?debug: lets the browser tests read the game state (it is the player's own client state).
if (import.meta.env.DEV || params.has('debug')) (window as unknown as { __arena: () => Game | null }).__arena = () => game;
