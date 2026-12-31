const { test, expect } = require('@playwright/test');
const os = require('os');
const path = require('path');
const { DatabaseSync } = require('node:sqlite');
const { register } = require('./account');

// The server's own database, as playwright.config.js names it.
const database = process.env.BUYANDCOOK_DB_PATH || path.join(os.tmpdir(), 'buyandcook-e2e', 'buyandcook-e2e.db');
const setIngredients = (id, json) => {
  const db = new DatabaseSync(database);
  try {
    db.prepare('UPDATE OwnRecipes SET IngredientsJson = ? WHERE Id = ?').run(json, id);
  } finally {
    db.close();
  }
};

const name = 'Суп бабусі Галі';
const ready = (page) => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });

// There is no page to add a recipe yet: the API does it.
async function bearer(request, account) {
  const response = await request.post('/api/auth/login', { data: account });
  return { Authorization: `Bearer ${(await response.json()).accessToken}` };
}

test('an own recipe works like any other and is gone after deleting', async ({ page, request }) => {
  page.setDefaultTimeout(10000);
  const account = await register(page);
  const headers = await bearer(request, account);
  const created = await request.post('/api/own-recipes', {
    headers,
    data: { name, ingredients: [{ name: 'Лемінці', quantity: 3, unit: 'шт' }], steps: ['Звари з любовʼю.'] },
  });
  expect(created.status()).toBe(201);
  const { id } = await created.json();

  await page.goto(`/?q=${encodeURIComponent('Суп бабусі')}`);
  await ready(page);
  const card = page.getByTestId('recipe-card').filter({ hasText: name });
  await expect(card.locator('.ui-letter')).toHaveText('С');
  await card.getByRole('button', { name, exact: true }).click();
  const panel = page.getByRole('dialog', { name });
  await expect(panel).toContainText('Звари з любовʼю.');
  await expect(panel.getByRole('button', { name: 'Надрукувати' })).toBeVisible();
  await expect(panel.getByRole('button', { name: 'Поділитися' })).toHaveCount(0);
  await expect(panel.getByRole('link', { name: /^Рецепт на / })).toHaveCount(0);
  await panel.getByRole('button', { name: `Зберегти: ${name}` }).click();
  await expect(panel.getByRole('button', { name: `Збережено: ${name}` })).toBeVisible();
  await panel.getByRole('button', { name: 'Додати в план' }).click();
  await expect(panel.getByRole('button', { name: 'Прибрати з плану' })).toBeVisible();
  await page.keyboard.press('Escape');

  await page.getByRole('button', { name: 'Відкрити список' }).click();
  const box = page.getByTestId('shopping-list').getByRole('checkbox', { name: 'Лемінці', exact: true });
  await box.click();
  await expect(box).toBeChecked();
  await page.reload();
  await ready(page);
  await page.getByRole('button', { name: 'Відкрити список' }).click();
  await expect(box).toBeChecked();

  await page.goto('/saved');
  await ready(page);
  // Under "Мої рецепти" and under the saved ones.
  await expect(page.getByRole('link', { name })).toHaveCount(2);

  await page.goto('/calendar?week=2026-12-30');
  await ready(page);
  await page.getByRole('button', { name: 'Додати: обід, середа 30 грудня', exact: true }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByRole('radio', { name }).check();
  await dialog.getByRole('button', { name: 'Додати в календар' }).click();
  await expect(page.locator('.ui-meal li').filter({ hasText: name })).toBeVisible();

  if (process.env.SILPO_API_STUB === 'true') {
    await page.goto('/silpo');
    await page.getByRole('link', { name: 'Увійти в Сільпо' }).click();
    await page.getByLabel('Адреса з номером будинку').fill('Київ, Тестова, 1');
    await page.getByRole('button', { name: 'Знайти' }).click();
    await page.getByRole('button', { name: 'Обрати', exact: true }).click();
    await page.getByRole('button', { name: 'Доставка додому' }).click();
    await page.getByRole('button', { name: 'Підтвердити час' }).click();
    await expect(page.getByTestId('silpo-row').filter({ hasText: 'Лемінці' })).toContainText('уже куплено');
  }

  expect((await request.delete(`/api/own-recipes/${id}`, { headers })).status()).toBe(204);
  await page.goto('/?list=1');
  await ready(page);
  await expect(page.getByRole('dialog', { name: 'Список покупок' })).toContainText('Додай страву, і ми складемо список.');
  await page.keyboard.press('Escape');
  await expect(page.getByTestId('recipe-card').filter({ hasText: name })).toHaveCount(0);
});

test('a recipe deleted in one tab is not added from a tab opened earlier', async ({ page, context, request }) => {
  page.setDefaultTimeout(10000);
  const account = await register(page);
  const headers = await bearer(request, account);
  const { id } = await (await request.post('/api/own-recipes', { headers, data: { name } })).json();
  expect((await request.put(`/api/saved/${id}`, { headers })).status()).toBe(204);
  const gone = 'Цей рецепт уже видалено.';

  await page.goto('/saved');
  await ready(page);
  await page.getByRole('button', { name: `Прибрати: ${name}` }).click();
  await expect(page.getByRole('button', { name: `Повернути: ${name}` })).toBeVisible();

  const calendar = await context.newPage();
  await calendar.goto('/calendar?week=2026-12-30');
  await ready(calendar);
  await calendar.getByRole('button', { name: 'Додати: обід, середа 30 грудня', exact: true }).click();
  const dialog = calendar.getByRole('dialog');
  await dialog.getByRole('radio', { name }).check();

  const home = await context.newPage();
  await home.goto(`/?recipe=${id}`);
  await ready(home);
  const panel = home.getByRole('dialog', { name });
  await expect(panel.getByRole('button', { name: 'Додати в план' })).toBeVisible();

  expect((await request.delete(`/api/own-recipes/${id}`, { headers })).status()).toBe(204);

  await panel.getByRole('button', { name: 'Додати в план' }).click();
  await expect(panel.getByRole('alert')).toHaveText(gone);
  await expect(panel.getByRole('button', { name: 'Додати в план' })).toBeVisible();
  // Reopened: the alert of the refused add must not pass for the one of the refused save.
  await home.keyboard.press('Escape');
  await home.getByTestId('recipe-card').filter({ hasText: name }).getByRole('button', { name, exact: true }).click();
  await expect(panel.getByRole('button', { name: 'Додати в план' })).toBeVisible();
  await expect(panel.getByRole('alert')).toHaveCount(0);
  await panel.getByRole('button', { name: `Зберегти: ${name}` }).click();
  await expect(panel.getByRole('alert')).toHaveText(gone);
  await expect(panel.getByRole('button', { name: `Зберегти: ${name}` })).toBeVisible();

  await dialog.getByRole('button', { name: 'Додати в календар' }).click();
  await expect(dialog.getByRole('alert')).toHaveText(gone);
  await expect(calendar.locator('.ui-meal li').filter({ hasText: name })).toHaveCount(0);

  await page.getByRole('button', { name: `Повернути: ${name}` }).click();
  await expect(page.getByRole('alert')).toHaveText(gone);
  await expect(page.getByRole('button', { name: `Повернути: ${name}` })).toBeVisible();

  const db = new DatabaseSync(database);
  try {
    for (const table of ['PlanItems', 'SavedRecipes', 'CalendarEntries']) {
      expect(db.prepare(`SELECT COUNT(*) AS n FROM ${table} WHERE RecipeId = ?`).get(id).n).toBe(0);
    }
  } finally {
    db.close();
  }
});

test('a refused add takes a deleted recipe out of a listed day read earlier', async ({ page, request }) => {
  page.setDefaultTimeout(10000);
  const account = await register(page);
  const headers = await bearer(request, account);
  const data = { name, ingredients: [{ name: 'Лемінці', quantity: 3, unit: 'шт' }] };
  const { id } = await (await request.post('/api/own-recipes', { headers, data })).json();
  expect((await request.put(`/api/calendar/2026-12-30/lunch/${id}`, { headers, data: { servings: 2 } })).status()).toBe(204);
  expect((await request.put('/api/list-days/2026-12-30', { headers })).status()).toBe(204);

  await page.goto(`/?recipe=${id}`);
  await ready(page);
  const panel = page.getByRole('dialog', { name });
  await expect(page.getByTestId('plan-bar')).toContainText('1 страва');

  expect((await request.delete(`/api/own-recipes/${id}`, { headers })).status()).toBe(204);
  await panel.getByRole('button', { name: 'Додати в план' }).click();
  await expect(panel.getByRole('alert')).toHaveText('Цей рецепт уже видалено.');
  await expect(page.getByTestId('plan-bar')).toHaveCount(0);
});

test('the Silpo page never fills the cart from a list it could not read in full', async ({ page, request }) => {
  test.skip(process.env.SILPO_API_STUB !== 'true', 'The cart flow writes to a real cart; it only runs on the stub');
  page.setDefaultTimeout(10000);
  const account = await register(page);
  const headers = await bearer(request, account);
  const data = { name, ingredients: [{ name: 'Лемінці', quantity: 3, unit: 'шт' }] };
  const { id } = await (await request.post('/api/own-recipes', { headers, data })).json();
  const stored = JSON.stringify([{ Name: 'Лемінці', Quantity: 3, Unit: 'шт' }]);
  expect((await request.put('/api/plan/plov-pork', { headers })).status()).toBe(204);
  const rows = page.getByTestId('silpo-row');
  const notice = page.getByRole('alert').filter({ hasText: 'список покупок неповний' });
  setIngredients(id, 'broken');

  // Catalogue recipes only: own recipes are not needed.
  await page.goto('/silpo');
  await page.getByRole('link', { name: 'Увійти в Сільпо' }).click();
  await page.getByLabel('Адреса з номером будинку').fill('Київ, Тестова, 1');
  await page.getByRole('button', { name: 'Знайти' }).click();
  await page.getByRole('button', { name: 'Обрати', exact: true }).click();
  await page.getByRole('button', { name: 'Доставка додому' }).click();
  await page.getByRole('button', { name: 'Підтвердити час' }).click();
  await expect(rows.filter({ hasText: 'Рис' }).first()).toBeVisible();
  await expect(notice).toHaveCount(0);

  setIngredients(id, stored);
  expect((await request.put(`/api/plan/${id}`, { headers })).status()).toBe(204);
  setIngredients(id, 'broken');
  await page.reload();
  await expect(notice).toHaveCount(1);
  await expect(rows).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Додати в кошик' })).toHaveCount(0);

  setIngredients(id, stored);
  await page.getByRole('link', { name: 'Спробувати ще' }).click();
  await expect(rows.filter({ hasText: 'Лемінці' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Додати в кошик' })).toBeVisible();
  await expect(notice).toHaveCount(0);
});
