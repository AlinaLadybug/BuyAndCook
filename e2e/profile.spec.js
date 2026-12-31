const { test, expect } = require('@playwright/test');
const { register } = require('./account');

// The server runs with Email:UseStub, so the letter is read from /dev/letters instead of a mailbox.
const letters = async (page, email) => (await page.request.get(`/dev/letters?to=${encodeURIComponent(email)}`)).json();

async function letterLink(page, email) {
  await expect.poll(async () => (await letters(page, email)).length).toBe(1);
  return (await letters(page, email))[0].text.match(/\S+\/confirm-email\?code=\S+/)[0];
}

const address = () => `e2e-new-${Date.now()}-${Math.random().toString(36).slice(2)}@example.com`;

async function askFor(page, email, password) {
  await page.getByLabel('Новий email').fill(email);
  await page.getByLabel('Поточний пароль').fill(password);
  await page.getByRole('button', { name: 'Надіслати листа' }).click();
}

async function signIn(page, email, password) {
  const form = page.locator('form[action="/account/login"]');
  await form.getByLabel('Email').fill(email);
  await form.getByLabel('Пароль').fill(password);
  await form.getByRole('button', { name: 'Увійти' }).click();
}

// DESIGN.md: no sideways scrolling, targets from 44px.
async function expectUiRules(page) {
  expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0);
  const small = await page.locator('.ui a.ui-link, .ui a.ui-btn, .ui a.ui-profile, .ui button, .ui input:not([type=hidden]), .ui-footer a')
    .filter({ visible: true })
    .evaluateAll((elements) => elements
      .filter((el) => el.getBoundingClientRect().height < 43.9 || el.getBoundingClientRect().width < 43.9)
      .map((el) => el.textContent.trim() || el.name));
  expect(small).toEqual([]);
}

test('a guest is sent to sign in and sees no link to the profile', async ({ page }) => {
  await page.goto('/');
  await expect(page.locator('.ui-header').getByRole('link', { name: 'Увійти' })).toBeVisible();
  await expect(page.getByRole('link', { name: 'Профіль' })).toHaveCount(0);

  await page.goto('/profile');
  await expect(page).toHaveURL(/\/login\?ReturnUrl=%2Fprofile$/);
});

test('every signed-in header leads to the profile and fits 320px', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 640 });
  await register(page);

  for (const url of ['/', '/help', '/calendar', '/saved', '/menus', '/recipes/new', '/silpo']) {
    await page.goto(url);
    // The interactive render replaces the prerendered header.
    await page.waitForLoadState('networkidle');
    const link = page.locator('.ui-header').getByRole('link', { name: 'Профіль' });
    await expect(link).toBeVisible();
    const box = await link.boundingBox();
    expect(Math.min(box.width, box.height), url).toBeGreaterThanOrEqual(43.9);
    const out = await page.locator('.ui-header').getByRole('button', { name: 'Вийти' }).boundingBox();
    // Inside the header's own 16px margin.
    expect(out.x + out.width, url).toBeLessThanOrEqual(304.5);
    const name = await page.locator('.ui-wordmark').boundingBox();
    expect(name.x + name.width, url).toBeLessThanOrEqual(box.x);
    expect(Math.abs(out.y + out.height / 2 - (box.y + box.height / 2)), url).toBeLessThan(2);
    expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth), url).toBeLessThanOrEqual(0);
  }

  await page.goto('/');
  await page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
  await page.getByRole('link', { name: 'Профіль' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Профіль' })).toBeVisible();
  await expectUiRules(page);
});

test('the email changes only after the link from the letter to the new address', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 640 });
  const account = await register(page);
  const email = address();

  await page.goto('/profile');
  await expect(page.getByText(account.email)).toBeVisible();
  await askFor(page, email, 'wrong-password');
  await expect(page.getByRole('alert')).toHaveText('Неправильний пароль.');
  await expect(page.getByRole('alert')).toBeInViewport();
  await expect(page.getByLabel('Новий email')).toHaveValue(email);
  await expect(page.getByLabel('Поточний пароль')).toHaveValue('');
  expect(page.url()).not.toContain('example');
  await expectUiRules(page);

  await askFor(page, email, account.password);
  await expect(page.getByRole('status').first()).toContainText('працює старий email');
  await expect(page.getByRole('alert')).toHaveCount(0);
  await expectUiRules(page);
  const link = await letterLink(page, email);

  // Signed out: the link asks to sign in with the old email and comes back.
  await page.context().clearCookies();
  await page.goto(link);
  await expect(page).toHaveURL(/\/login\?ReturnUrl=/);
  await signIn(page, account.email, account.password);
  await expect(page.getByRole('heading', { level: 1, name: 'Новий email' })).toBeVisible();
  expect(page.url()).toBe(link);
  await expectUiRules(page);
  await page.getByRole('button', { name: 'Змінити email' }).click();

  await expect(page).toHaveURL(/\/profile\?changed=1$/);
  await expect(page.getByRole('status')).toContainText('Email змінено');
  await expect(page.getByText(email)).toBeVisible();

  await page.goto(link);
  await expect(page.getByRole('alert')).toContainText('Посилання не діє');
  await expectUiRules(page);

  await page.context().clearCookies();
  await page.goto('/login');
  await signIn(page, account.email, account.password);
  await expect(page).toHaveURL(/\/login\?error=login/);
  await signIn(page, email, account.password);
  await page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
});

test('a taken address gets the same answer and no letter', async ({ page }) => {
  const taken = await register(page);
  await page.context().clearCookies();
  const account = await register(page);
  await page.goto('/profile');
  await askFor(page, taken.email, account.password);
  await expect(page).toHaveURL(/\/profile\?sent=1$/);
  await expect(page.getByRole('status').first()).toContainText('Якщо ця адреса вільна');

  // Letters are sent in order: once a later one is here, the taken address has had its turn.
  await page.context().clearCookies();
  const later = await register(page);
  await page.goto('/profile');
  const email = address();
  await askFor(page, email, later.password);
  await letterLink(page, email);
  expect(await letters(page, taken.email)).toEqual([]);
});

test('another account cannot confirm the change', async ({ page }) => {
  const account = await register(page);
  const email = address();
  await page.goto('/profile');
  await askFor(page, email, account.password);
  const link = await letterLink(page, email);

  await page.context().clearCookies();
  await register(page);
  await page.goto(link);
  await expect(page.getByRole('alert')).toContainText('Посилання не діє');
  await expect(page.getByRole('button', { name: 'Змінити email' })).toHaveCount(0);
  await expect(page.getByText(email)).toHaveCount(0);
  await page.getByRole('link', { name: 'До профілю' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Профіль' })).toBeVisible();
});
