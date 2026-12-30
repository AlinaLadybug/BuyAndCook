const { test, expect } = require('@playwright/test');
const { recipes } = require('../src/BuyAndCook.Mobile/wwwroot/data/recipes.json');

const [first, second] = recipes;
const password = 'Test-password-1';

const ready = (page) => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });

// DESIGN.md: no sideways scrolling, targets from 44px.
async function expectUiRules(page) {
  for (const width of [360, 768, 1440]) {
    await page.setViewportSize({ width, height: 800 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0);

    const targets = page.locator('.ui').locator('button, a.ui-btn, a.ui-link, a.ui-navlink, .ui-tabbar a').filter({ visible: true });
    expect(await targets.count()).toBeGreaterThan(0);
    const small = await targets.evaluateAll((elements) => elements
      .filter((el) => el.getBoundingClientRect().height < 43.9 || el.getBoundingClientRect().width < 43.9)
      .map((el) => `${el.textContent.trim()}: ${el.getBoundingClientRect().height}`));
    expect(small).toEqual([]);
  }
}

// One account for the whole story: sign-in attempts are limited per minute.
test('a guest signs in and manages the saved recipes', async ({ page, request }) => {
  const email = `e2e-saved-${Date.now()}@example.com`;
  await page.goto('/saved');
  await expect(page).toHaveURL(/\/login\?ReturnUrl=%2Fsaved$/);
  const form = page.locator('form[action="/account/register"]');
  await form.getByLabel('Email').fill(email);
  await form.getByLabel('Пароль').fill(password);
  await form.getByRole('button', { name: 'Зареєструватися' }).click();
  await expect(page).toHaveURL((url) => url.pathname === '/saved');
  await ready(page);
  await expect(page.getByRole('heading', { name: 'Збережені рецепти' })).toBeVisible();
  await expect(page.getByText('Тут поки порожньо.')).toBeVisible();
  await expect(page.getByRole('link', { name: 'Знайти рецепт' })).toHaveAttribute('href', '/');
  await expectUiRules(page);

  const login = await request.post('/api/auth/login', { data: { email, password } });
  const headers = { Authorization: `Bearer ${(await login.json()).accessToken}` };
  for (const recipe of [first, second]) {
    expect((await request.put(`/api/saved/${recipe.id}`, { headers })).status()).toBe(204);
  }
  await page.reload();
  await ready(page);
  const rows = page.getByRole('main').getByRole('listitem');
  await expect(rows).toHaveCount(2);
  const row = rows.filter({ hasText: first.name });
  await expect(row.getByRole('link', { name: first.name })).toHaveAttribute('href', `/?recipe=${first.id}`);
  await expectUiRules(page);

  const saved = async () => (await (await request.get('/api/saved', { headers })).json()).recipeIds;
  await row.getByRole('button', { name: `Прибрати: ${first.name}` }).click();
  await expect(row).toContainText('Прибрано');
  await expect(rows).toHaveCount(2);
  await expect.poll(saved).toEqual([second.id]);
  await expectUiRules(page);

  await row.getByRole('button', { name: `Повернути: ${first.name}` }).click();
  await expect(row).not.toContainText('Прибрано');
  await expect.poll(async () => (await saved()).sort()).toEqual([first.id, second.id].sort());

  // A removed row is gone only after the page is left.
  await row.getByRole('button', { name: `Прибрати: ${first.name}` }).click();
  await expect(row).toContainText('Прибрано');
  await page.reload();
  await ready(page);
  await expect(rows).toHaveCount(1);

  await rows.getByRole('link', { name: second.name }).click();
  await expect(page.getByRole('dialog', { name: second.name })).toBeVisible();

  // A save that the database refuses: the account is gone while the page is still open.
  await page.goto('/saved');
  await ready(page);
  await rows.getByRole('button', { name: `Прибрати: ${second.name}` }).click();
  await expect(rows).toContainText('Прибрано');
  expect((await request.delete('/api/account', { headers })).status()).toBe(204);
  await rows.getByRole('button', { name: `Повернути: ${second.name}` }).click();
  await expect(page.getByRole('alert')).toHaveText('Не вдалося повернути рецепт.');
  await expect(rows).toContainText('Прибрано');
});
