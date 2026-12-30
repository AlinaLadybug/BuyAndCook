const { test, expect } = require('@playwright/test');
const { register } = require('./account');

const ready = (page) => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
const title = (name) => `${name} · BuyAndCook`;

test('the tab title follows the page, with no full load', async ({ page }) => {
  await register(page);
  // Every title the head holds while the page starts. Blazor swaps the prerendered one for its own within
  // a few milliseconds, so a moment with none is not counted; a second, blank or different one is.
  await page.addInitScript(() => {
    window.titles = [];
    new MutationObserver(() => {
      const found = [...document.querySelectorAll('head title')].map((el) => el.textContent);
      if (window.titles.length || found.length) window.titles.push(found);
    }).observe(document, { subtree: true, childList: true, characterData: true });
  });
  await page.goto('/');
  await ready(page);
  await expect(page).toHaveTitle(title('Рецепти'));
  await expect(page.locator('head title')).toHaveCount(1);
  expect(await page.evaluate(() => [...new Set(window.titles.filter((found) => found.length).map((found) => found.join(' | ')))]))
    .toEqual([title('Рецепти')]);
  await page.evaluate(() => { window.sameDocument = true; });

  const follow = async (name, heading) => {
    await page.locator('.ui-header-nav, .ui-footer, .ui-help').getByRole('link', { name, exact: true }).click();
    await expect(page).toHaveTitle(title(heading));
  };
  await follow('Календар', 'Календар');
  await follow('Збережені', 'Збережені рецепти');
  await follow('Допомога', 'Допомога');
  await follow('Відкрити кошик Сільпо', 'Кошик Сільпо');
  for (const name of ['Допомога', 'Збережені рецепти', 'Календар', 'Рецепти']) {
    await page.goBack();
    await expect(page).toHaveTitle(title(name));
  }

  for (const name of ['Календар', 'Збережені рецепти', 'Допомога', 'Кошик Сільпо']) {
    await page.goForward();
    await expect(page).toHaveTitle(title(name));
  }
  await expect(page.locator('head title')).toHaveCount(1);
  expect(await page.evaluate(() => window.sameDocument)).toBe(true);
});

test('a link pressed while the connection starts still gets its title', async ({ page }) => {
  await register(page);
  // Hold back every answer of the server from the start of the circuit until the link is followed.
  const held = [];
  let holding = true;
  await page.routeWebSocket(/\/_blazor\?/, (socket) => {
    const server = socket.connectToServer();
    server.onMessage((message) => holding ? held.push(() => socket.send(message)) : socket.send(message));
  });
  await page.goto('/help');
  await expect.poll(() => held.length).toBeGreaterThan(0);
  await page.locator('.ui-header-nav').getByRole('link', { name: 'Збережені' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Збережені рецепти' })).toBeVisible();
  holding = false;
  held.splice(0).forEach((send) => send());
  await ready(page);
  await expect(page).toHaveTitle(title('Збережені рецепти'));
  await expect(page.locator('head title')).toHaveCount(1);
});

test('a static page has its title and starts no connection', async ({ page }) => {
  const circuits = [];
  page.on('websocket', (socket) => circuits.push(socket.url()));
  page.on('request', (request) => request.url().includes('/_blazor/negotiate') && circuits.push(request.url()));

  for (const [address, name] of [
    ['/menus', 'Готові меню'],
    ['/login', 'Вхід'],
    ['/forgot-password', 'Забутий пароль'],
    ['/no-such-page', 'Такої сторінки немає'],
    ['/Error', 'Щось пішло не так'],
  ]) {
    await page.goto(address, { waitUntil: 'networkidle' });
    await expect(page).toHaveTitle(title(name));
    await expect(page.locator('head title')).toHaveCount(1);
  }
  expect(circuits).toEqual([]);
});
