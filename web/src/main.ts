import './styles.css';
import { JoinMode, type Snapshot } from './net/protocol';
import { GameSession } from './game/session';
import { InputState, aimVector } from './game/input';
import { Renderer, type Scene, type ShipView } from './render/renderer';
import { DT, TICK_RATE } from './sim/constants';
import { Hud } from './ui/hud';

const canvas = document.querySelector<HTMLCanvasElement>('#game')!;
const menu = document.querySelector<HTMLElement>('#menu')!;
const form = document.querySelector<HTMLFormElement>('#menu-form')!;
const nameInput = document.querySelector<HTMLInputElement>('#name')!;
const codeInput = document.querySelector<HTMLInputElement>('#code')!;
const menuError = document.querySelector<HTMLElement>('#menu-error')!;

const renderer = new Renderer(canvas);
const input = new InputState(canvas);
const hud = new Hud();

nameInput.value = localStorage.getItem('arena.name') ?? '';
const params = new URLSearchParams(location.search);
if (params.get('room')) codeInput.value = params.get('room')!.toUpperCase();

let session: GameSession | null = null;
let tickAccumulator = 0;
let lastFrame = performance.now();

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
    await s.connect(mode, code, name, true);
    start(s);
  } catch (err) {
    menuError.textContent = (err as Error).message;
  } finally {
    form.querySelectorAll('button').forEach((b) => (b.disabled = false));
  }
});

function start(s: GameSession) {
  session = s;
  s.onClose = (reason) => stop(reason);
  menu.hidden = true;
  input.enabled = true;
  hud.show(s);
  tickAccumulator = 0;
  canvas.focus();
}

function stop(reason = '') {
  session?.close();
  session = null;
  input.enabled = false;
  hud.hide();
  menu.hidden = false;
  menuError.textContent = reason;
  nameInput.focus();
}

window.addEventListener('keydown', (e) => {
  if (e.code === 'Escape' && session) stop();
});

document.addEventListener('visibilitychange', () => {
  // A hidden tab stops sending inputs; send one neutral input so the ship does not keep drifting.
  if (document.hidden && session?.latest) session.sendInput(0, 0, 0, 0, false, session.latest.tick, 0);
});

/** Client tick: sample input and send it, 30 times a second. */
function clientTick(s: GameSession, snap: Snapshot) {
  const [mx, my] = input.move();
  const own = snap.own;
  const [wx, wy] = renderer.screenToWorld(input.mouseX, input.mouseY, own.x / 16, own.y / 16);
  const [ax, ay] = aimVector(wx - own.x / 16, wy - own.y / 16);
  // Phase 2: no interpolation yet, so the player sees the newest snapshot.
  s.sendInput(mx, my, ax, ay, input.fire(), snap.tick, 0);
}

function frame(now: number) {
  const dt = Math.min((now - lastFrame) / 1000, 0.25);
  lastFrame = now;
  const s = session;
  const snap = s?.latest;
  if (s && snap) {
    tickAccumulator += dt;
    while (tickAccumulator >= DT) {
      tickAccumulator -= DT;
      clientTick(s, snap);
    }
    renderer.draw(buildScene(s, snap, now));
    hud.update(s, snap, now);
  } else {
    renderer.draw({ camX: 800, camY: 500, ships: [], pickupMask: 0, shots: [], ghosts: [], now });
  }
  requestAnimationFrame(frame);
}

/** Phase 2: everything straight from the newest snapshot. */
function buildScene(s: GameSession, snap: Snapshot, now: number): Scene {
  const me = s.welcome!.slot;
  const ships: ShipView[] = [];
  snap.entities.forEach((e, slot) => {
    if (!e) return;
    ships.push({
      slot,
      x: e.x / 16,
      y: e.y / 16,
      aim: (e.aim / 256) * Math.PI * 2,
      hp: e.hp,
      shield: e.shield,
      flags: e.flags,
      name: s.roster.get(slot)?.name ?? '',
      me: slot === me,
    });
  });
  return { camX: snap.own.x / 16, camY: snap.own.y / 16, ships, pickupMask: snap.pickupMask, shots: s.shots, ghosts: [], now };
}

void TICK_RATE;
requestAnimationFrame(frame);
