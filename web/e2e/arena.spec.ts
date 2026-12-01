import { expect, test, type Page } from '@playwright/test';

async function quickPlay(page: Page, name: string) {
  await page.goto('/?debug=1');
  await page.getByLabel('Pilot name').fill(name);
  await page.getByRole('button', { name: 'Quick play' }).click();
  await expect(page.locator('#hud-room')).toContainText('Room');
  await page.waitForFunction(() => (window as any).__arena()?.session.latest?.tick > 0);
}

test('join quick play, receive snapshots, open the netcode overlay', async ({ page }) => {
  await quickPlay(page, 'E2E');
  const t0 = await page.evaluate(() => (window as any).__arena().session.latest.tick);
  await page.waitForTimeout(500);
  const t1 = await page.evaluate(() => (window as any).__arena().session.latest.tick);
  expect(t1 - t0).toBeGreaterThan(10); // ~15 snapshots in 500 ms at 30 Hz

  await page.keyboard.press('Backquote');
  await expect(page.locator('#overlay')).toBeVisible();
  await expect(page.getByLabel('Client prediction')).toBeChecked();
});

/**
 * With 150 ms of simulated round trip: how long after a key press does the player's own ship
 * move on screen? With prediction it should be the next client tick; without, a full round trip.
 */
test('prediction hides 150 ms of latency; turning it off shows it', async ({ page }) => {
  await quickPlay(page, 'Latency');
  await page.keyboard.press('Backquote');

  const measure = async (preset: 'on' | 'off') => {
    await page.locator(`[data-preset=${preset}]`).click();
    await page.waitForTimeout(1500);
    return page.evaluate(async () => {
      const g = (window as any).__arena();
      const dir = g.session.latest.own.x / 16 < 800 ? 'KeyD' : 'KeyA';
      const drawnX = () => (g.overlay.settings.prediction && g.predictor.state ? g.predictor.state.x : g.session.latest.own.x / 16);
      const x0 = drawnX();
      const corrections0 = g.predictor.corrections;
      const t0 = performance.now();
      window.dispatchEvent(new KeyboardEvent('keydown', { code: dir }));
      let moved = -1;
      while (performance.now() - t0 < 2000) {
        await new Promise((r) => setTimeout(r, 2));
        if (moved < 0 && drawnX() !== x0) moved = performance.now() - t0;
        if (moved >= 0 && performance.now() - t0 > 800) break;
      }
      window.dispatchEvent(new KeyboardEvent('keyup', { code: dir }));
      return { moved: Math.round(moved), rtt: g.session.rtt, corrections: g.predictor.corrections - corrections0 };
    });
  };

  const on = await measure('on');
  const off = await measure('off');
  console.log(`150 ms simulated RTT: own ship moves after ${on.moved} ms with prediction, ${off.moved} ms without (measured RTT ${on.rtt} / ${off.rtt} ms); corrections while moving with reconciliation: ${on.corrections}`);
  expect(on.moved).toBeLessThan(60);
  expect(off.moved).toBeGreaterThan(140);
});
