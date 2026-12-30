const { test, expect } = require('@playwright/test');

async function openLogin(page) {
  await page.goto('/login');
  await page.waitForSelector('[data-testid="login-ready"]', { state: 'attached' });
}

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

  await page.waitForSelector('[data-testid="login-ready"]', { state: 'attached' });
  await expect(page).toHaveURL(/\/login\?error=login$/);
  await expect(page.getByRole('alert')).toContainText('Невірний email або пароль.');
  // Still there after the interactive render has replaced the prerendered page.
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
