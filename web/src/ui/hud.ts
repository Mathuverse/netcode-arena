import type { Snapshot } from '../net/protocol';
import type { GameSession } from '../game/session';
import { MAX_HP, TICK_RATE } from '../sim/constants';

const $ = <T extends HTMLElement>(sel: string) => document.querySelector<T>(sel)!;

export class Hud {
  private readonly root = $('#hud');
  private readonly room = $('#hud-room');
  private readonly timer = $('#hud-timer');
  private readonly score = $('#hud-score');
  private readonly hp = $('#hud-hp');
  private readonly shield = $('#hud-shield');
  private readonly feed = $('#killfeed');
  private readonly banner = $('#banner');
  private readonly board = $('#scoreboard');
  private showBoard = false;
  private feedCount = 0;

  constructor() {
    window.addEventListener('keydown', (e) => {
      if (e.code === 'Tab' && !this.root.hidden) { e.preventDefault(); this.showBoard = true; }
    });
    window.addEventListener('keyup', (e) => { if (e.code === 'Tab') this.showBoard = false; });
    $('#scores-btn').addEventListener('click', () => { this.showBoard = !this.showBoard; });
  }

  show(s: GameSession) {
    this.root.hidden = false;
    const w = s.welcome!;
    this.room.textContent = w.isPrivate ? `Private room ${w.roomCode}` : `Room ${w.roomCode}`;
    this.feed.replaceChildren();
    this.feedCount = 0;
  }

  hide() {
    this.root.hidden = true;
    this.board.hidden = true;
  }

  update(s: GameSession, snap: Snapshot, now: number) {
    const secs = Math.ceil(snap.phaseTicksLeft / TICK_RATE);
    this.timer.textContent = snap.phase === 0 ? `${Math.floor(secs / 60)}:${String(secs % 60).padStart(2, '0')}` : `Next round in ${secs}`;
    const mine = s.scores.get(s.welcome!.slot);
    this.score.textContent = mine ? `${mine.kills} kills · ${mine.deaths} deaths` : '';
    this.hp.style.width = `${(snap.own.hp / (MAX_HP + 50)) * 100}%`;
    this.shield.style.width = `${(snap.own.shield / (MAX_HP + 50)) * 100}%`;

    const alive = (snap.own.flags & 1) !== 0;
    if (snap.phase === 1) {
      const best = [...s.scores.values()].sort((a, b) => b.kills - a.kills || a.deaths - b.deaths)[0];
      const who = best ? (best.slot === s.welcome!.slot ? 'You win' : `${s.roster.get(best.slot)?.name ?? '?'} wins`) : '';
      this.setBanner(`Round ${snap.round} over${best ? ` · ${who} with ${best.kills} kills` : ''}`);
    }
    else if (!alive) this.setBanner(`Respawning in ${Math.ceil(snap.own.respawnTicks / TICK_RATE)}`);
    else this.setBanner('');

    while (this.feedCount < s.kills.length) {
      const k = s.kills[this.feedCount++]!;
      const div = document.createElement('div');
      div.textContent = `${s.roster.get(k.killer)?.name ?? '?'} → ${s.roster.get(k.victim)?.name ?? '?'}`;
      this.feed.prepend(div);
      while (this.feed.children.length > 4) this.feed.lastElementChild!.remove();
    }
    if (s.kills.length && now - s.kills[s.kills.length - 1]!.at > 5000) this.feed.replaceChildren();

    this.board.hidden = !(this.showBoard || snap.phase === 1);
    if (!this.board.hidden) this.renderBoard(s);
  }

  private setBanner(text: string) {
    this.banner.hidden = text === '';
    if (this.banner.textContent !== text) this.banner.textContent = text;
  }

  private renderBoard(s: GameSession) {
    const rows = [...s.scores.values()].sort((a, b) => b.kills - a.kills || a.deaths - b.deaths);
    const body = this.board.querySelector('tbody')!;
    body.replaceChildren(...rows.map((r) => {
      const tr = document.createElement('tr');
      if (r.slot === s.welcome!.slot) tr.className = 'me';
      const entry = s.roster.get(r.slot);
      for (const v of [entry?.name ?? '?', String(r.kills), String(r.deaths)]) {
        const td = document.createElement('td');
        td.textContent = v;
        if (entry?.isBot) td.className = 'bot';
        tr.append(td);
      }
      return tr;
    }));
  }
}
