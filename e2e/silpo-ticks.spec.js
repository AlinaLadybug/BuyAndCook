const { test, expect } = require('@playwright/test');
const os = require('os');
const path = require('path');
const { DatabaseSync } = require('node:sqlite');
const { register } = require('./account');

test.skip(process.env.SILPO_API_STUB !== 'true', 'The cart flow writes to a real cart; it only runs on the stub');

const row = (page, name) => page.getByTestId('silpo-row').filter({ has: page.locator('strong', { hasText: new RegExp(`^${name}$`) }) });
const tick = (page, name) => page.getByTestId('shopping-list').getByRole('checkbox', { name, exact: true });

async function chooseDelivery(page) {
  await page.getByRole('link', { name: 'Увійти в Сільпо' }).click();
  await page.getByLabel('Адреса з номером будинку').fill('Київ, Тестова, 1');
  await page.getByRole('button', { name: 'Знайти' }).click();
  await page.getByRole('button', { name: 'Обрати', exact: true }).click();
  await page.getByRole('button', { name: 'Доставка додому' }).click();
  await page.getByRole('button', { name: 'Підтвердити час' }).click();
}

// The server's own database, as playwright.config.js names it.
const database = process.env.BUYANDCOOK_DB_PATH || path.join(os.tmpdir(), 'buyandcook-e2e', 'buyandcook-e2e.db');
const sql = (statement) => {
  const db = new DatabaseSync(database);
  try {
    db.exec(statement);
  } finally {
    db.close();
  }
};

test('with unreadable ticks warns once and chooses everything but the basics', async ({ page }) => {
  page.setDefaultTimeout(10000);
  await register(page);
  await page.getByTestId('recipe-card').filter({ hasText: 'Плов' }).getByRole('button', { name: 'Додати: Плов' }).click();
  await page.getByRole('button', { name: 'Відкрити список' }).click();
  await tick(page, 'Рис').click();
  await expect(tick(page, 'Рис')).toBeChecked();

  sql('ALTER TABLE ListTicks RENAME TO ListTicksAway');
  try {
    await page.goto('/silpo');
    await chooseDelivery(page);
    const warning = page.getByText('Не вдалося завантажити позначки «куплено»');
    await expect(warning).toHaveCount(1);
    await expect(row(page, 'Рис').getByRole('checkbox')).toBeChecked();
    for (const item of await page.getByTestId('silpo-row').all()) {
      const basic = (await item.innerText()).includes('мабуть, є вдома');
      await expect(item.getByRole('checkbox').first()).toBeChecked({ checked: !basic });
    }

    await page.getByRole('button', { name: 'Додати в кошик' }).click();
    await expect(page.getByTestId('silpo-result')).toContainText('Готово');
    await expect(warning).toHaveCount(0);
  } finally {
    sql('ALTER TABLE ListTicksAway RENAME TO ListTicks');
  }
});

test('products ticked as bought stay out of the cart until chosen', async ({ page }) => {
  page.setDefaultTimeout(10000);
  await register(page);
  await page.getByTestId('recipe-card').filter({ hasText: 'Плов' }).getByRole('button', { name: 'Додати: Плов' }).click();
  await page.getByRole('button', { name: 'Відкрити список' }).click();
  for (const name of ['Рис', 'Родзинки']) {
    await tick(page, name).click();
    await expect(tick(page, name)).toBeChecked();
  }
  await page.getByRole('button', { name: 'Зібрати кошик у Сільпо' }).click();
  await chooseDelivery(page);

  for (const name of ['Рис', 'Родзинки']) {
    await expect(row(page, name)).toContainText('уже куплено');
    await expect(row(page, name).getByRole('checkbox')).not.toBeChecked();
  }
  await expect(row(page, 'Свиняча підчеревина').getByRole('checkbox')).toBeChecked();
  await expect(row(page, 'Свиняча підчеревина')).not.toContainText('уже куплено');
  // The bought ones come last.
  await expect(page.locator('.silpo-row-head strong').last()).toHaveText(/^(Рис|Родзинки)$/);
  await expect(page.getByText('Усе зі списку вже куплено.')).toHaveCount(0);
  await expect(page.getByText('Не вдалося завантажити позначки')).toHaveCount(0);

  // Searching differently does not choose it either. Another product shows that the search has finished.
  await row(page, 'Рис').getByText('Шукати інакше').click();
  await row(page, 'Рис').getByLabel('Пошук: Рис').fill('бринза тестова');
  await row(page, 'Рис').getByRole('button', { name: 'Шукати', exact: true }).click();
  await expect(row(page, 'Рис').getByRole('combobox')).toContainText('Бринза');
  await expect(row(page, 'Рис').getByRole('checkbox')).not.toBeChecked();

  await page.getByRole('button', { name: 'Додати в кошик' }).click();
  await expect(page.getByTestId('silpo-result')).toContainText('Готово');
  await page.reload();
  await expect(row(page, 'Свиняча підчеревина')).toContainText('Уже в кошику');
  for (const name of ['Рис', 'Родзинки']) {
    await expect(row(page, name)).not.toContainText('Уже в кошику');
  }

  // One chosen by hand goes in, the other stays out.
  await row(page, 'Рис').getByRole('checkbox').check();
  await page.getByRole('button', { name: 'Додати в кошик' }).click();
  await expect(page.getByTestId('silpo-result')).toContainText('Додано в кошик позицій: 1.');
  await page.reload();
  await expect(row(page, 'Рис')).toContainText('Уже в кошику: 3');
  await expect(row(page, 'Родзинки')).not.toContainText('Уже в кошику');

  // With the whole list ticked the page says so and keeps the rows.
  await page.goto('/?list=1');
  const boxes = page.getByTestId('shopping-list').getByRole('checkbox');
  await expect(boxes.first()).toBeEnabled();
  for (const box of await boxes.all()) {
    if (!(await box.isChecked())) {
      await box.click();
      await expect(box).toBeChecked();
    }
  }
  await page.goto('/silpo');
  await expect(page.getByText('Усе зі списку вже куплено.')).toBeVisible();
  await expect(row(page, 'Свиняча підчеревина').getByRole('checkbox')).not.toBeChecked();
});
