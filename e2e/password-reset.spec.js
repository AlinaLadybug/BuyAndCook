const { test, expect } = require('@playwright/test');
const { register } = require('./account');

// The server runs with Email:UseStub, so the letter is read from /dev/letters instead of a mailbox.
async function letterLink(page, email) {
  let letters = [];
  await expect.poll(async () => {
    letters = await (await page.request.get(`/dev/letters?to=${encodeURIComponent(email)}`)).json();
    return letters.length;
  }).toBe(1);
  return letters[0].text.match(/\S+\/reset-password\?\S+/)[0];
}

// DESIGN.md: no sideways scrolling, targets from 44px.
async function expectUiRules(page) {
  expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0);
  const small = await page.locator('.ui a.ui-link, .ui a.ui-btn, .ui button, .ui input:not([type=hidden]), .ui-footer a')
    .filter({ visible: true })
    .evaluateAll((elements) => elements
      .filter((el) => el.getBoundingClientRect().height < 43.9 || el.getBoundingClientRect().width < 43.9)
      .map((el) => el.textContent.trim() || el.name));
  expect(small).toEqual([]);
}

for (const width of [360, 1440]) {
  test(`a forgotten password is restored by a letter at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 800 });
    const account = await register(page);
    await page.context().clearCookies();

    await page.goto('/login');
    await expectUiRules(page);
    await page.getByRole('link', { name: 'Не пам\'ятаєш пароль?' }).click();
    await expect(page.getByRole('heading', { level: 1, name: 'Забутий пароль' })).toBeVisible();
    await expectUiRules(page);
    await page.getByLabel('Email').fill(account.email);
    await page.getByRole('button', { name: 'Надіслати листа' }).click();
    await expect(page.getByRole('status')).toContainText('Якщо такий акаунт є');
    await expectUiRules(page);

    const link = await letterLink(page, account.email);
    // Nothing that leaves this page may carry its address.
    const referrers = [];
    page.on('request', (request) => {
      if (!request.isNavigationRequest()) referrers.push(request.headers().referer || '');
    });
    await page.goto(link);
    await page.waitForLoadState('networkidle');
    expect(referrers.filter((referrer) => referrer.includes('reset-password'))).toEqual([]);
    await expectUiRules(page);
    await page.getByLabel('Новий пароль').fill('New-password-2');
    await page.getByRole('button', { name: 'Змінити пароль' }).click();

    await expect(page).toHaveURL(/\/login\?reset=done$/);
    await expect(page.getByRole('status')).toHaveText('Пароль змінено. Увійди з новим паролем.');
    await expectUiRules(page);
    const form = page.locator('form[action="/account/login"]');
    await form.getByLabel('Email').fill(account.email);
    await form.getByLabel('Пароль').fill('New-password-2');
    await form.getByRole('button', { name: 'Увійти' }).click();
    await page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });

    await page.goto(link);
    await expect(page.getByRole('alert')).toContainText('Посилання не діє');
    await expectUiRules(page);
    await page.getByRole('link', { name: 'Надіслати новий лист' }).click();
    await expect(page.getByRole('heading', { level: 1, name: 'Забутий пароль' })).toBeVisible();
  });
}

// An open page is loaded again only when its account stops being valid, never because the connection came back.
const ready = (page) => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });

for (const who of ['a guest', 'a signed-in person']) {
  test(`a lost connection does not reload the page of ${who}`, async ({ page }) => {
    let connections = 0;
    let socket;
    await page.routeWebSocket(/_blazor/, (ws) => {
      connections++;
      socket = ws;
      ws.connectToServer();
    });
    if (who !== 'a guest') await register(page);
    await page.goto('/');
    await ready(page);
    await page.getByTestId('recipe-card').first().getByRole('button').first().click();
    const recipe = page.locator('dialog.ui-recipe-panel');
    await expect(recipe).toHaveAttribute('open', '');
    await page.evaluate(() => (window.stale = true));

    const before = connections;
    await socket.close();
    await expect.poll(() => connections).toBeGreaterThan(before);
    await expect(page.locator('#components-reconnect-modal')).toBeHidden();
    // Long enough for a reload, asked for by the server after the reconnect, to happen.
    await page.waitForTimeout(3000);

    expect(await page.evaluate(() => window.stale)).toBe(true);
    await expect(recipe).toHaveAttribute('open', '');
  });
}

test('an open page is loaded again, once, after a password reset', async ({ page, browser, baseURL }) => {
  // The server checks open pages once a minute.
  test.setTimeout(180 * 1000);
  const account = await register(page);
  await page.goto('/');
  await ready(page);
  await expect(page.locator('.ui-header').getByRole('button', { name: 'Вийти' })).toBeVisible();
  let loads = 0;
  page.on('load', () => loads++);

  const context = await browser.newContext({ baseURL });
  const other = await context.newPage();
  await other.goto('/forgot-password');
  await other.getByLabel('Email').fill(account.email);
  await other.getByRole('button', { name: 'Надіслати листа' }).click();
  await other.goto(await letterLink(other, account.email));
  await other.getByLabel('Новий пароль').fill('New-password-2');
  await other.getByRole('button', { name: 'Змінити пароль' }).click();
  await expect(other).toHaveURL(/reset=done/);
  await context.close();

  await expect(page.locator('.ui-header').getByRole('link', { name: 'Увійти' })).toBeVisible({ timeout: 120 * 1000 });
  await page.waitForTimeout(3000);
  expect(loads).toBe(1);
});

async function openResetForm(page) {
  const account = await register(page);
  await page.context().clearCookies();
  await page.goto('/forgot-password');
  await page.getByLabel('Email').fill(account.email);
  await page.getByRole('button', { name: 'Надіслати листа' }).click();
  await page.goto(await letterLink(page, account.email));
  await page.getByLabel('Новий пароль').fill('New-password-2');
}

test('a second press changes the password once', async ({ page }) => {
  let posts = 0;
  await page.route(/\/account\/reset-password/, async (route) => {
    posts++;
    // Slow enough for the second click to land before the answer.
    await new Promise((resolve) => setTimeout(resolve, 1000));
    await route.continue();
  });
  await openResetForm(page);

  // A second press while the first post is on its way. Chromium itself merges an instant double click.
  await page.getByRole('button', { name: 'Змінити пароль' }).evaluate((button) => {
    button.click();
    setTimeout(() => button.click(), 300);
  });

  await expect(page).toHaveURL(/\/login\?reset=done$/);
  expect(posts).toBe(1);
});

test.describe('with scripts off', () => {
  test.use({ javaScriptEnabled: false });

  test('the password can still be changed', async ({ page }) => {
    // Without scripts the registration form leads to a page with no circuit: go straight on.
    await page.goto('/login');
    const form = page.locator('form[action="/account/register"]');
    const email = `e2e-${Date.now()}-noscript@example.com`;
    await form.getByLabel('Email').fill(email);
    await form.getByLabel('Пароль').fill('Test-password-1');
    await form.getByRole('button', { name: 'Зареєструватися' }).click();
    await page.context().clearCookies();
    await page.goto('/forgot-password');
    await page.getByLabel('Email').fill(email);
    await page.getByRole('button', { name: 'Надіслати листа' }).click();
    await page.goto(await letterLink(page, email));
    await page.getByLabel('Новий пароль').fill('New-password-2');
    await page.getByRole('button', { name: 'Змінити пароль' }).click();

    await expect(page).toHaveURL(/\/login\?reset=done$/);
  });
});
