const { test, expect } = require('@playwright/test');

// Call coach: the agent's answers are faked here, so each test decides what was heard.
const TOPICS = ['Problem', 'Team', 'Budget', 'Date'];
const live = (more = {}) => ({ state: 'listening', seconds: 754, online: [], coach: true, thinking: false, error: null, errorFrom: null,
  said: [{ id: 1, text: "The budget isn't fixed yet." }], ask: { id: 1, text: 'Who decides it, and by when?', quote: "The budget isn't fixed yet" },
  topics: TOPICS.map((text, i) => ({ text, done: i < 2 })), ...more });
const idle = (state = 'ready', more = {}) => ({ state, online: [], coach: true, topics: TOPICS.map((text) => ({ text, done: false })), ...more });

async function layout(page, answer) {
  await page.addInitScript((answer) => {
    window.__coach = answer; window.__posts = [];
    localStorage.setItem('pb-demo-config', JSON.stringify({ night: { enabled: false }, shortcuts: [],
      pages: [{ id: 'test', title: 'Test', enabled: true, widgets: [{ id: 'co', type: 'coach', x: 0, y: 0, w: 12, h: 6, options: { control: true } }] }] }));
    let real = window.fetch;
    const mine = (url, init) => {
      const at = String(url).match(/\/api\/coach(?:\/(\w+))?\?(.*)$/);
      if (!at) return real(url, init);
      if (at[1]) { window.__posts.push(at[1] + '?' + at[2]); if (window.__after?.[at[1]]) window.__coach = window.__after[at[1]]; }
      return Promise.resolve(window.__fail ? new Response('{}', { status: 500 }) : new Response(JSON.stringify(at[1] ? { ok: true } : window.__coach), { headers: { 'content-type': 'application/json' } }));
    };
    // the demo puts its own fetch in place after this script: keep this one in front of it
    Object.defineProperty(window, 'fetch', { configurable: true, get: () => mine, set: (f) => { real = f; } });
  }, answer);
  await page.goto('/panel/');
  await expect(page.locator('.w-coach')).toBeVisible();
}
const now = (page, answer) => page.evaluate((a) => { window.__coach = a; }, answer);

test('nothing is heard before the button that says everyone agreed', async ({ page }) => {
  await layout(page, idle());
  await expect(page.locator('.co-ready')).toContainText('not your microphone');
  await expect(page.locator('.co-where')).toHaveText('Stays on your network');
  await expect(page.locator('.co-call')).toBeHidden();
  expect(await page.evaluate(() => window.__posts)).toEqual([]);
  await page.evaluate((a) => { window.__after = { start: a }; }, live());
  await page.locator('.co-ready .co-start').click();
  await expect(page.locator('.co-ask')).toHaveText('Who decides it, and by when?');
  expect(await page.evaluate(() => window.__posts)).toEqual(['start?widget=test%2Fco&told=true']);
});

test('what was said, the question and the topics are shown, with the red light and the time', async ({ page }) => {
  await layout(page, live());
  await expect(page.locator('.co-said')).toHaveText("“The budget isn't fixed yet”");
  await expect(page.locator('.co-time')).toHaveText('12:34');
  await expect(page.locator('.co-dot')).toBeVisible();
  await expect(page.locator('.co-call .co-topic.done')).toHaveText(['Problem', 'Team']);
  await page.locator('.co-call .co-topic').nth(2).click();
  await page.locator('.co-next').click();
  await expect.poll(() => page.evaluate(() => window.__posts)).toEqual(['tick?widget=test%2Fco&topic=2&on=true', 'next?widget=test%2Fco']);
});

test('a server on the internet is named before and during the call', async ({ page }) => {
  await layout(page, idle('ready', { online: ['api.example.com'] }));
  await expect(page.locator('.co-where')).toHaveText('Sent to api.example.com');
  await now(page, live({ online: ['api.example.com'] }));
  await expect(page.locator('.co-to')).toHaveText('Sent to api.example.com', { timeout: 8000 });
});

for (const [state, text] of [['off', 'Let this phone start listening'], ['setup', 'Add a speech server'], ['online', 'on the internet'], ['busy', 'Another phone']]) {
  test(`it says why it cannot start: ${state}`, async ({ page }) => {
    await layout(page, idle(state));
    await expect(page.locator('.co-why')).toContainText(text);
    await expect(page.locator('.co-ready .co-start')).toBeDisabled();
  });
}

test('after Stop only the topics stay, and Done clears them', async ({ page }) => {
  await layout(page, live());
  await expect(page.locator('.co-stop')).toBeVisible();
  await now(page, idle());
  await expect(page.locator('.co-ended')).toContainText('What was said is gone');
  await expect(page.locator('.co-ended .co-topic')).toHaveCount(4);
  await expect(page.locator('.w-coach')).not.toContainText('Who decides it');
  await page.locator('.co-ended .co-start').click();
  await expect(page.locator('.co-ready')).toBeVisible();
});

test('a server that fails is named, and what is on screen stays', async ({ page }) => {
  await layout(page, live({ error: 'key', errorFrom: 'chat' }));
  await expect(page.locator('.co-to')).toHaveText('The server refused the key');
  await expect(page.locator('.co-ask')).toHaveText('Who decides it, and by when?');
  await now(page, live({ error: 'slow', errorFrom: 'speech' }));
  await expect(page.locator('.co-to')).toHaveText('The speech server does not answer');
});

test('captions only, without a chat server', async ({ page }) => {
  await layout(page, live({ coach: false, ask: null }));
  await expect(page.locator('.co-said')).toContainText('budget');
  await expect(page.locator('.co-ask')).toBeHidden();
  await expect(page.locator('.co-next')).toBeHidden();
});

test('out of sight it stops asking, so the agent ends the session', async ({ page }) => {
  await layout(page, live());
  await expect(page.locator('.co-time')).toHaveText('12:34');
  await page.evaluate(() => document.body.classList.add('night'));
  await page.waitForTimeout(1200);
  await now(page, live({ seconds: 900 }));
  await page.waitForTimeout(1500);
  await expect(page.locator('.co-time')).toHaveText('12:34');
});

test('text from the call is never markup, and the longest question fits', async ({ page }) => {
  const long = 'Before we go on, could you walk me through who signs the budget off, when they meet next, and what they would need to see from us in order to say yes to it?';
  await layout(page, live({ ask: { id: 2, text: long, quote: '<img src=x onerror=alert(1)>' } }));
  await expect(page.locator('.co-said')).toHaveText('“<img src=x onerror=alert(1)>”');
  expect(await page.locator('.w-coach img').count()).toBe(0);
  const cut = () => page.locator('.co-ask').evaluate((el) => el.scrollHeight - el.clientHeight);
  for (const size of [{ width: 780, height: 360 }, { width: 360, height: 780 }]) {
    await page.setViewportSize(size);
    await expect.poll(cut).toBeLessThanOrEqual(1);
    const [next, card] = [await page.locator('.co-next').boundingBox(), await page.locator('.w-coach').boundingBox()];
    expect(next.y + next.height).toBeLessThanOrEqual(card.y + card.height);
  }
});
