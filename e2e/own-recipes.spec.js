const { test, expect } = require('@playwright/test');
const { register } = require('./account');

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
  await expect(page.getByRole('link', { name })).toBeVisible();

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
