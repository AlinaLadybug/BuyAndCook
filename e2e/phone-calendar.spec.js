const { test, expect } = require('@playwright/test');
const { register } = require('./account');

// The server's clock says which day is today, so the tests ask the page. On a Monday today is at the top
// already and nothing is scrolled: the checks of "stays where it was" then prove nothing, but still hold.
test.use({ viewport: { width: 390, height: 664 } });

const ready = (page) => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
const today = (page) => page.locator('.ui-day[aria-current="date"]');
const scrolled = (page) => page.evaluate(() => scrollY);
const isMonday = (page) => page.locator('.ui-day').first().evaluate((day) => day.hasAttribute('aria-current'));
// The page answers nothing at once about a scroll that does not come: give it the time one would take.
const settle = (page) => page.waitForTimeout(1000);

async function expectTodayOnTop(page) {
  await expect(today(page)).toHaveCount(1);
  if (await isMonday(page)) {
    await settle(page);
    expect(await scrolled(page)).toBe(0);
    return;
  }

  // Just below the top of the screen, or as far as the page goes: a Sunday has little under it.
  await expect.poll(() => today(page).evaluate((day) => {
    const { top } = day.getBoundingClientRect();
    const end = scrollY + innerHeight >= document.documentElement.scrollHeight - 1;
    return scrollY > 0 && top >= 0 && (top <= 16 || end);
  })).toBe(true);
}

async function expectStays(page, position = 0) {
  await expect(today(page)).toHaveCount(1);
  await settle(page);
  expect(await scrolled(page)).toBe(position);
}

// Not page.reload(): in Firefox it opens the address as a new entry of the history, which is not a reload.
async function reload(page) {
  await Promise.all([page.waitForEvent('load'), page.evaluate(() => location.reload())]);
  await ready(page);
}

// Keeps the browser's messages back until asked: the page is drawn, but not live yet.
async function holdCircuit(page, holding = true) {
  const held = [];
  await page.routeWebSocket(/_blazor/, (ws) => {
    const server = ws.connectToServer();
    ws.onMessage((message) => holding ? held.push(() => server.send(message)) : server.send(message));
    server.onMessage((message) => ws.send(message));
  });
  const release = async () => {
    holding = false;
    held.splice(0).forEach((send) => send());
    await ready(page);
  };
  release.hold = () => holding = true;
  return release;
}

async function open(page, url = '/calendar') {
  await page.goto(url);
  await ready(page);
}

test('opens on today, with the keyboard focus and the way up as before', async ({ page, request }) => {
  const account = await register(page);
  // Dishes make today long enough to reach the very top: an empty weekend ends the page before that.
  const login = await request.post('/api/auth/login', { data: account });
  const headers = { Authorization: `Bearer ${(await login.json()).accessToken}` };
  const date = new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Kyiv' }).format(new Date());
  for (const meal of ['breakfast', 'lunch', 'dinner']) {
    expect((await request.put(`/api/calendar/${date}/${meal}/plov-pork`, { headers, data: { servings: 2 } })).status()).toBe(204);
  }

  await open(page);
  await expectTodayOnTop(page);
  if (!await isMonday(page)) {
    expect(await today(page).evaluate((day) => day.getBoundingClientRect().top)).toBeLessThanOrEqual(16);
  }
  await expect(today(page).locator('.ui-day-head')).not.toBeFocused();
  // Turn after turn: Firefox takes one turn of the wheel no further than a screen.
  await expect.poll(async () => {
    await page.mouse.wheel(0, -5000);
    return scrolled(page);
  }).toBe(0);
  await expect(page.getByRole('heading', { level: 1, name: 'Календар' })).toBeInViewport();
  await expect(page.getByRole('navigation', { name: 'Тижні' })).toBeInViewport();

  // From another page of the app, by the tab bar.
  await open(page, '/saved');
  await page.locator('.ui-tabbar').getByRole('link', { name: 'Календар' }).click();
  await expectTodayOnTop(page);
});

test('is not scrolled again after an edit or a return to the tab', async ({ page }) => {
  await register(page);
  await open(page);
  const monday = await page.locator('.ui-day').first().getByRole('button', { name: /^Додати: обід/ }).getAttribute('aria-label');
  await expect(today(page)).toHaveCount(1);
  await page.getByRole('link', { name: 'Наступний тиждень' }).click();
  await expect(today(page)).toHaveCount(0);
  await page.getByRole('link', { name: 'Поточний тиждень' }).click();
  await expectStays(page);

  // A dish for Monday: the page is then opened anew and edited from its top.
  await page.getByRole('button', { name: monday, exact: true }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByRole('radio').first().check();
  await dialog.getByRole('button', { name: 'Додати в календар' }).click();
  await expect(page.locator('.ui-meal li')).toHaveCount(1);
  await open(page);
  await expectTodayOnTop(page);
  await page.evaluate(() => scrollTo(0, 0));
  const more = page.getByRole('button', { name: /^Більше порцій: / });
  await more.scrollIntoViewIfNeeded();
  const position = await scrolled(page);
  await more.click();
  await expect(page.locator('.ui-meal li')).toContainText('3 порції');
  await page.evaluate(() => document.dispatchEvent(new Event('visibilitychange')));
  await expectStays(page, position);
});

test('stays as the person left it on a reload and on Back', async ({ page }) => {
  await register(page);
  await open(page);
  await expectTodayOnTop(page);
  await page.evaluate(() => scrollTo(0, 0));
  await reload(page);
  await expectStays(page);

  await page.locator('.ui-tabbar').getByRole('link', { name: 'Збережені' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Збережені' })).toBeVisible();
  await page.goBack();
  await expectStays(page);
});

test('is not scrolled after the person scrolled', async ({ page }) => {
  await register(page);
  const release = await holdCircuit(page);
  await page.goto('/calendar');
  await page.mouse.wheel(0, 150);
  await expect.poll(() => scrolled(page)).toBe(150);
  await release();
  await expectStays(page, 150);
});

test('is not scrolled after the person touched the page', async ({ page }) => {
  await register(page);
  const release = await holdCircuit(page);
  await page.goto('/calendar');
  await page.getByRole('heading', { level: 1, name: 'Календар' }).click();
  await release();
  await expectStays(page);
});

test('opens on today again after a visit to another page', async ({ page }) => {
  await register(page);
  await open(page);
  await expectTodayOnTop(page);
  const tabs = page.locator('.ui-tabbar');
  await tabs.getByRole('link', { name: 'Збережені' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Збережені' })).toBeVisible();
  await tabs.getByRole('link', { name: 'Календар' }).click();
  await expectTodayOnTop(page);
});

test('is not scrolled after a touch while the week loads from another page', async ({ page }) => {
  await register(page);
  const release = await holdCircuit(page, false);
  await open(page, '/saved');
  release.hold();
  await page.locator('.ui-tabbar').getByRole('link', { name: 'Календар' }).click();
  await expect(page).toHaveURL(/\/calendar$/);
  // The old page is still on the screen.
  await page.getByRole('heading', { level: 1, name: 'Збережені' }).click();
  await release();
  await expectStays(page);
});

test('is not scrolled for an address that asks for something', async ({ page }) => {
  await register(page);
  await open(page);
  // This week by its date, and what adding a menu brings.
  const week = await page.getByRole('link', { name: 'Наступний тиждень' }).getAttribute('href');
  const monday = new Date(`${week.split('=')[1]}T00:00:00Z`);
  monday.setUTCDate(monday.getUTCDate() - 7);
  await open(page, `/calendar?week=${monday.toISOString().slice(0, 10)}`);
  await expectStays(page);
  await open(page, '/calendar?added=1');
  await expectStays(page);
});

test('is not scrolled at a width over a phone', async ({ page }) => {
  await register(page);
  for (const width of [700, 1440]) {
    await page.setViewportSize({ width, height: 500 });
    await open(page);
    await expectStays(page);
  }
});
