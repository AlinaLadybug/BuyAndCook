const { test, expect } = require('@playwright/test');

const openLogin = (page) => page.goto('/login');

test('an empty or invalid email is explained and not sent', async ({ page }) => {
  await openLogin(page);
  const posts = [];
  page.on('request', (request) => request.method() === 'POST' && request.url().includes('/account/') && posts.push(request.url()));

  for (const action of ['/account/login', '/account/register']) {
    const form = page.locator(`form[action="${action}"]`);
    const email = form.getByLabel('Email');
    const message = () => email.evaluate((input) => input.validationMessage);

    await form.locator('button').click();
    await expect(email).toBeFocused();
    expect(await message()).not.toBe('');
    expect(await form.getByLabel('Пароль').evaluate((input) => input.validity.valueMissing)).toBe(true);

    await email.fill('not-an-email');
    await form.getByLabel('Пароль').fill('Test-password-1');
    await form.locator('button').click();
    await expect(email).toBeFocused();
    expect(await message()).not.toBe('');
  }

  expect(posts).toEqual([]);
  await expect(page).toHaveURL(/\/login$/);
});

test('a failed sign-in keeps the email out of the address', async ({ page }) => {
  await openLogin(page);
  const form = page.locator('form[action="/account/login"]');
  await form.getByLabel('Email').fill('nobody@example.com');
  await form.getByLabel('Пароль').fill('wrong-password');
  await form.getByRole('button', { name: 'Увійти' }).click();

  await expect(page).toHaveURL(/\/login\?error=login$/);
  await expect(page.getByRole('alert')).toContainText('Невірний email або пароль.');
  await expect(form.getByLabel('Email')).toHaveValue('nobody@example.com');
  await expect(form.getByLabel('Пароль')).toHaveValue('');
  await expect(page.locator('form[action="/account/register"]').getByLabel('Email')).toHaveValue('');
});

// DESIGN.md: no sideways scrolling, targets from 44px, visible focus.
for (const width of [360, 768, 1440]) {
  test(`login UI rules at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 800 });
    await openLogin(page);
    expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0);

    const targets = page.locator('.ui a, .ui button, .ui input').filter({ visible: true });
    expect(await targets.count()).toBeGreaterThan(5);
    expect(await targets.evaluateAll((elements) => elements
      .filter((el) => el.getBoundingClientRect().height < 43.9)
      .map((el) => `${el.textContent.trim() || el.name}: ${el.getBoundingClientRect().height}`))).toEqual([]);

    await page.getByRole('link', { name: 'BuyAndCook' }).focus();
    await page.keyboard.press('Tab');
    await expect(page.getByRole('link', { name: 'Переглянути рецепти без входу' })).toHaveCSS('outline-width', '3px');
  });
}

test('text typed before the scripts arrive is not lost', async ({ page }) => {
  let release;
  const held = new Promise((resolve) => { release = resolve; });
  // The script, and with it everything that opens the _blazor websocket.
  await page.route(/blazor\.web[^/]*\.js|\/_blazor/, async (route) => {
    await held;
    await route.continue();
  });
  await page.goto('/login', { waitUntil: 'commit' });
  const email = page.locator('form[action="/account/login"]').getByLabel('Email');
  await email.fill('early@example.com');

  release();
  await page.waitForLoadState('networkidle');
  await expect(email).toHaveValue('early@example.com');
});

// Both leave with a full load: the interactive router does not know the static page's route.
test('interactive pages lead to the static login page and Back returns', async ({ page, browserName }) => {
  const errors = [];
  // Firefox closes the socket before the full load leaves the page, and Blazor's pending send reports it.
  page.on('pageerror', (error) => {
    if (browserName !== 'firefox' || error.message !== 'WebSocket is not in the OPEN state') errors.push(error.message);
  });
  const ready = () => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
  const expectLogin = async () => {
    await expect(page).toHaveURL(/\/login(\?|$)/);
    await expect(page).toHaveTitle('Вхід · BuyAndCook');
    await expect(page.locator('form[action="/account/login"] input[name="__RequestVerificationToken"]')).toHaveCount(1);
    await expect(page.locator('#components-reconnect-modal')).toBeHidden();
  };

  await page.goto('/');
  await ready();
  await page.locator('.ui-header').getByRole('link', { name: 'Увійти' }).click();
  await expectLogin();
  await page.goBack();
  await expect(page).toHaveURL(/\/$/);
  await ready();

  // The NotAuthorized redirect, which runs in the circuit.
  await page.evaluate(() => window.Blazor.navigateTo('/silpo'));
  await expectLogin();
  expect(errors).toEqual([]);
});
