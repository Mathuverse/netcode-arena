import { expect, test, type Page } from '@playwright/test';

/** Runs in the page: steer with key events along routes that avoid every wall of the map. */
const DRIVE = ({ gx, gy, strafe }: { gx: number; gy: number; strafe: boolean }) => {
  const g = (window as any).__arena();
  const keys = new Set<string>();
  const press = (want: string[]) => {
    for (const k of keys) if (!want.includes(k)) { window.dispatchEvent(new KeyboardEvent('keyup', { code: k })); keys.delete(k); }
    for (const k of want) if (!keys.has(k)) { window.dispatchEvent(new KeyboardEvent('keydown', { code: k })); keys.add(k); }
  };
  let strafeUp = true;
  let flipAt = 0;
  setInterval(() => {
    const p = g.predictor.state;
    if (!p) return press([]);
    const near = Math.abs(p.x - gx) < 10 && Math.abs(p.y - gy) < 40;
    if (near && strafe) {
      const now = performance.now();
      if (now > flipAt) { strafeUp = !strafeUp; flipAt = now + 450; }
      return press([strafeUp ? 'KeyW' : 'KeyS']);
    }
    if (near) return press([]);
    // Route: slide sideways to an edge column (x < 160 or x > 1440, no walls there), then up, then along y 120.
    if (Math.abs(p.y - gy) > 30 && p.x > 160 && p.x < 1440) return press([p.x < 800 ? 'KeyA' : 'KeyD']);
    if (Math.abs(p.y - gy) > 30) return press([p.y > gy ? 'KeyW' : 'KeyS']);
    return press([p.x < gx ? 'KeyD' : 'KeyA']);
  }, 20);
};

async function join(page: Page, name: string) {
  await page.goto('/?debug=1');
  await page.getByLabel('Pilot name').fill(name);
  await page.getByRole('button', { name: 'Quick play' }).click();
  await page.waitForFunction(() => (window as any).__arena()?.session.latest?.tick > 0);
}

/**
 * Two players in one room at 150 ms simulated RTT. The target strafes up and down; the shooter
 * aims exactly at where it sees the target (the interpolated position) and fires. Only shots with
 * a clear line of sight within range count. Hit rate with lag compensation on vs off.
 */
test('lag compensation turns shots at the drawn target into hits', async ({ browser }) => {
  test.setTimeout(120_000);
  const target = await (await browser.newContext()).newPage();
  const shooter = await (await browser.newContext()).newPage();
  await join(target, 'Target');
  await join(shooter, 'Shooter');

  // Both pilots drive to the clear top lane (y = 120): shooter at x 250, target at x 700.
  // The target then strafes up and down across the line of fire, and drives back after respawning.
  await target.evaluate(DRIVE, { gx: 700, gy: 120, strafe: true });
  await shooter.evaluate(DRIVE, { gx: 250, gy: 120, strafe: false });

  const run = (lagComp: boolean) => shooter.evaluate(async (lagComp) => {
    const g = (window as any).__arena();
    const s = g.overlay.settings;
    Object.assign(s, { rttMs: 150, jitterMs: 10, lossPct: 0, prediction: true, reconciliation: true, interpolation: true, lagCompensation: lagComp });
    g.applySettings(s);
    await new Promise((r) => setTimeout(r, 8000)); // drive into position
    const me = g.session.welcome.slot;
    let hits = 0;
    const rewinds: number[] = [];
    const original = g.session.onSnapshot;
    g.session.onSnapshot = (snap: any) => {
      original(snap);
      for (const sh of snap.shots) {
        if (sh.shooter !== me) continue;
        rewinds.push(sh.rewindMs);
        if (sh.target !== 255) hits++;
      }
    };
    let fired = 0;
    const why: Record<string, number> = {};
    const skip = (k: string) => { why[k] = (why[k] ?? 0) + 1; };
    const targetSlot = () => [...g.session.roster.values()].find((r: any) => r.name === 'Target')?.slot;
    const { rayWalls } = await import('/src/sim/geometry.ts');
    const { MAP } = await import('/src/sim/map.ts');
    const end = performance.now() + 25_000;
    while (performance.now() < end) {
      await new Promise((r) => setTimeout(r, 300));
      const snap = g.session.latest;
      const rt = g.renderTick(snap, performance.now());
      const t = g.interp.sample(rt).get(targetSlot());
      const p = g.predictor.state;
      if (!t) { skip('target not in view'); continue; }
      if (!(t.e.flags & 1) || t.e.flags & 2) { skip('target dead or protected'); continue; }
      if (!p || !(snap.own.flags & 1)) { skip('shooter dead'); continue; }
      const dx = t.x - p.x;
      const dy = t.y - p.y;
      const dist = Math.hypot(dx, dy);
      if (dist > 800 || dist < 60) { skip('distance'); continue; }
      if (rayWalls(MAP, p.x, p.y, dx / dist, dy / dist, 900) < dist) { skip('wall in the way'); continue; }
      // Aim through the renderer's own transform, then hold fire for one client tick.
      const r = g.renderer;
      g.input.mouseX = innerWidth / 2 + dx * r.scale;
      g.input.mouseY = innerHeight / 2 + dy * r.scale;
      g.input.firing = true;
      await new Promise((r) => setTimeout(r, 40));
      g.input.firing = false;
      fired++;
    }
    await new Promise((r) => setTimeout(r, 600));
    g.session.onSnapshot = original;
    rewinds.sort((a, b) => a - b);
    return { fired, hits, why, rewindMedian: rewinds[Math.floor(rewinds.length / 2)] ?? 0, unacked: g.predictor.unacked };
  }, lagComp);

  const on = await run(true);
  const off = await run(false);
  const pct = (x: { fired: number; hits: number }) => Math.round((100 * x.hits) / Math.max(1, x.fired));
  console.log(JSON.stringify({ on, off }));
  console.log(`150 ms RTT, target strafing at full speed: lag compensation on ${on.hits}/${on.fired} hits (${pct(on)} %), off ${off.hits}/${off.fired} (${pct(off)} %)`);
  test.skip(on.fired < 10 || off.fired < 10, 'spawned without line of sight; not enough clean shots to compare');
  expect(pct(on)).toBeGreaterThan(pct(off) + 20);
});
