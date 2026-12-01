import { chromium } from '@playwright/test';
const browser = await chromium.launch({ channel: 'chrome' });
const p = await browser.newPage();
for (let a = 1; ; a++) { try { await p.goto('https://arena.mathuverse.dev/?debug=1', { waitUntil: 'domcontentloaded', timeout: 60_000 }); break; } catch (e) { console.log('load attempt ' + a + ' failed'); if (a === 3) throw e; } }
await p.getByLabel('Pilot name').fill('Soak');
await p.getByRole('button', { name: 'Quick play' }).click();
await p.waitForFunction(() => window.__arena()?.session.latest?.tick > 0);
const start = Date.now();
let last = 0;
for (let m = 1; m <= 17; m++) {
  await p.waitForTimeout(60_000);
  const s = await p.evaluate(() => { const g = window.__arena(); return g ? { tick: g.session.latest.tick, inGame: true } : { inGame: false }; });
  console.log(`${m} min: ${JSON.stringify(s)} advancing=${s.tick > last}`);
  if (!s.inGame) break;
  last = s.tick;
}
console.log(`done after ${Math.round((Date.now() - start) / 60000)} min`);
await browser.close();
