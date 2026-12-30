const { chromium } = require('playwright');
(async () => {
  const b = await chromium.launch({ channel: 'msedge' });
  const p = await b.newPage({ viewport: { width: 390, height: 720 }, deviceScaleFactor: 2 });
  await p.goto('http://127.0.0.1:8765/panel/');
  await p.waitForSelector('.co-ready .co-start:not([disabled])', { timeout: 20000 });
  await p.click('.co-ready .co-start');
  await p.waitForFunction(() => /budget|agency/i.test(document.querySelector('.co-said').textContent), null, { timeout: 170000 }).catch((e) => console.log(String(e).slice(0, 90)));
  await p.screenshot({ path: 'result/call.png' });
  console.log('PHONE SHOWS:', await p.locator('.co-said').innerText());
  await p.click('.co-stop'); await p.waitForTimeout(800);
  await b.close();
})().catch((e) => { console.log(e); process.exit(1); });
