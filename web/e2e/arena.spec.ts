import { expect, test, type Page } from '@playwright/test';

async function quickPlay(page: Page, name: string) {
  await page.goto('/?debug=1');
  await page.getByLabel('Pilot name').fill(name);
  await page.getByRole('button', { name: 'Quick play' }).click();
  await expect(page.locator('#hud-room')).toContainText('Room');
  await page.waitForFunction(() => (window as any).__arena()?.session.latest?.tick > 0);
}

test('join quick play, receive snapshots, open the netcode overlay', async ({ page }) => {
  // Anything the page loads must pass the CSP. (Cloudflare can inject its analytics beacon on the
  // live site; it is blocked on purpose and ignored here.)
  const violations: string[] = [];
  page.on('console', (m) => {
    if (m.type() === 'error' && /Content Security Policy|Failed to load resource/.test(m.text()) && !m.text().includes('cloudflareinsights')) violations.push(m.text());
  });
  await quickPlay(page, 'E2E');
  const t0 = await page.evaluate(() => (window as any).__arena().session.latest.tick);
  await page.waitForTimeout(500);
  const t1 = await page.evaluate(() => (window as any).__arena().session.latest.tick);
  expect(t1 - t0).toBeGreaterThan(10); // ~15 snapshots in 500 ms at 30 Hz

  await page.keyboard.press('Backquote');
  await expect(page.locator('#overlay')).toBeVisible();
  await expect(page.getByLabel('Client prediction')).toBeChecked();

  await page.goto('/about.html');
  await expect(page.getByRole('heading', { name: 'About the netcode' })).toBeVisible();
  await page.waitForLoadState('networkidle');
  expect(violations).toEqual([]);
});

/**
 * With 150 ms of simulated round trip: how long after a key press does the player's own ship
 * move on screen? With prediction it should be the next client tick; without, a full round trip.
 */
test('prediction hides 150 ms of latency; turning it off shows it', async ({ page }) => {
  test.setTimeout(120_000);
  await quickPlay(page, 'Latency');
  await page.keyboard.press('Backquote');

  const measure = async (preset: 'on' | 'off') => {
    await page.locator(`[data-preset=${preset}]`).click();
    await page.waitForTimeout(1500);
    return page.evaluate(async () => {
      const g = (window as any).__arena();
      const alive = () => (g.session.latest.own.flags & 1) !== 0 && g.session.latest.phase === 0;
      const drawnX = () => (g.overlay.settings.prediction && g.predictor.state ? g.predictor.state.x : g.session.latest.own.x / 16);
      const samples: number[] = [];
      let corrections = 0;
      // Bots share the room and may shoot the ship mid-sample: such samples are discarded.
      for (let attempt = 0; attempt < 15 && samples.length < 5; attempt++) {
        // Alive and fully stopped (the ship coasts for ~1.4 s after a key is released).
        const still = () => alive() && g.session.latest.own.vx === 0 && g.session.latest.own.vy === 0 && (!g.predictor.state || (g.predictor.state.vx === 0 && g.predictor.state.vy === 0));
        while (!still()) await new Promise((r) => setTimeout(r, 50));
        await new Promise((r) => setTimeout(r, 200));
        const dir = g.session.latest.own.x / 16 < 800 ? 'KeyD' : 'KeyA';
        const x0 = drawnX();
        const c0 = g.predictor.corrections;
        const t0 = performance.now();
        window.dispatchEvent(new KeyboardEvent('keydown', { code: dir }));
        let moved = -1;
        let died = false;
        while (performance.now() - t0 < 1500) {
          await new Promise((r) => setTimeout(r, 2));
          if (!alive()) died = true;
          if (moved < 0 && drawnX() !== x0) moved = performance.now() - t0;
          if (moved >= 0 && performance.now() - t0 > 400) break;
        }
        window.dispatchEvent(new KeyboardEvent('keyup', { code: dir }));
        if (!died && moved >= 0) { samples.push(moved); corrections += g.predictor.corrections - c0; }
      }
      samples.sort((a, b) => a - b);
      return { moved: Math.round(samples[Math.floor(samples.length / 2)] ?? -1), n: samples.length, all: samples.map(Math.round), rtt: g.session.rtt, corrections };
    });
  };

  const on = await measure('on');
  const off = await measure('off');
  console.log(`150 ms simulated RTT, median of ${on.n}/${off.n} key presses: own ship moves after ${on.moved} ms with prediction [${on.all}], ${off.moved} ms without [${off.all}] (measured RTT ${on.rtt} / ${off.rtt} ms); corrections with reconciliation: ${on.corrections}`);
  expect(on.moved).toBeLessThan(60);
  expect(off.moved).toBeGreaterThan(140);
});
