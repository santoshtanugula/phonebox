const { chromium, devices } = require('playwright');
(async () => {
  const b = await chromium.launch({ channel: 'chrome' }); const c = await b.newContext({ ...devices['Pixel 7'], timezoneId: 'Asia/Kolkata', permissions: ['clipboard-read', 'clipboard-write'] }); const p = await c.newPage();
  for (let i = 0; ; i++) { try { const r = await p.goto(process.env.URL); if (r.ok()) break; } catch (e) { if (i > 14) throw new Error('the address did not open'); } await p.waitForTimeout(3000); }
  const code = await p.locator('#c').textContent(); await p.click('button'); await p.fill('#bpCode', code); await p.keyboard.press('Enter');
  await p.waitForSelector('.co-ready .co-start:not([disabled])', { timeout: 30000 }); console.log('PAIRED'); await p.locator('.co-ready .co-start').tap();
  const t0 = Date.now(); for (const w of ['report', 'operations', 'budget', 'director']) { await p.waitForFunction((w) => document.querySelector('.co-said').textContent.includes(w), w, { timeout: 70000 }); console.log('HEARD', w, Math.round((Date.now() - t0) / 1000) + ' s'); }
  await p.locator('.co-topic:visible').first().tap(); await p.waitForTimeout(1500); console.log('TICKED', await p.locator('.co-call .co-topic.done').count());
  await p.locator('.co-stop').tap(); await p.waitForSelector('.co-ended', { state: 'visible' }); console.log('STOPPED, words left:', await p.locator('.co-said p').count()); await b.close();
})().catch((e) => { console.log('FAILED', String(e).slice(0, 200)); process.exit(1); });
