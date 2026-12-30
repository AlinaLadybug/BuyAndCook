const { test, expect } = require('@playwright/test');
const { register } = require('./account');

test.skip(process.env.SILPO_API_STUB !== 'true', 'The cart flow writes to a real cart; it only runs on the stub');

const row = (page, name) => page.getByTestId('silpo-row').filter({ has: page.locator('strong', { hasText: new RegExp(`^${name}$`) }) });

test('recipe to Silpo cart', async ({ page }) => {
  page.setDefaultTimeout(10000);
  await register(page);
  const plov = page.getByTestId('recipe-card').filter({ hasText: 'Плов' });
  await plov.getByRole('button', { name: 'Додати: Плов' }).click();
  await page.getByRole('button', { name: 'Відкрити список' }).click();
  await expect(page.getByTestId('plan-dishes')).toContainText('Плов');
  await page.getByRole('button', { name: 'Зібрати кошик у Сільпо' }).click();

  // Sign in, then choose where and when, because this guest has no cart yet.
  await page.getByRole('link', { name: 'Увійти в Сільпо' }).click();
  await page.getByLabel('Адреса з номером будинку').fill('Київ, Тестова, 1');
  await page.getByRole('button', { name: 'Знайти' }).click();
  await page.getByRole('button', { name: 'Обрати', exact: true }).click();
  await page.getByRole('button', { name: 'Доставка додому' }).click();
  await page.getByRole('button', { name: 'Підтвердити час' }).click();
  await expect(page.getByTestId('silpo-delivery')).toContainText('вулиця Тестова');

  // Basics are offered but not included; amounts follow the recipe.
  await expect(row(page, 'Сіль').getByRole('checkbox')).not.toBeChecked();
  await expect(row(page, 'Рис').getByRole('checkbox')).toBeChecked();
  await expect(row(page, 'Свиняча підчеревина')).toContainText('1 кг');
  await row(page, 'Родзинки').getByRole('checkbox').uncheck();
  if (process.env.SHOTS) await page.screenshot({ path: `${process.env.SHOTS}/products.png`, fullPage: true });

  await page.getByRole('button', { name: 'Додати в кошик' }).click();
  await expect(page.getByTestId('silpo-result')).toContainText('Готово');
  await expect(page.getByTestId('silpo-result')).toContainText('приймає замовлення від 799,00');
  await expect(page.getByRole('link', { name: 'Відкрити кошик у Сільпо' })).toHaveAttribute('href', /^https:\/\/silpo\.ua\//);

  // Second visit: the cart is reused, and existing products are not silently increased.
  await page.reload();
  await expect(page.getByTestId('silpo-delivery')).toContainText('Вони залишаться');
  await expect(row(page, 'Рис')).toContainText('Уже в кошику: 1');
  await expect(page.getByRole('button', { name: 'Додати в кошик' })).toBeEnabled({ timeout: 5000 }); // raisins are still missing
  // When the recipes need more than the cart holds, only the difference is offered.
  await page.getByRole('button', { name: 'Більше: Рис' }).click();
  await expect(row(page, 'Рис')).toContainText('Бракує 1 шт');
  await page.getByRole('button', { name: 'Менше: Рис' }).click();

  // A tick made before the shortfall appeared must not add on top of it.
  await row(page, 'Рис').getByLabel(/Додати ще/).check();
  await page.getByRole('button', { name: 'Більше: Рис' }).click();
  await page.getByRole('button', { name: 'Додати в кошик' }).click();
  await expect(page.getByTestId('silpo-result')).toContainText('Готово');
  await page.reload();
  await expect(row(page, 'Рис')).toContainText('Уже в кошику: 2');

  // An explicit extra on top of what the recipe needs.
  await row(page, 'Рис').getByLabel(/Додати ще/).check();
  await page.getByRole('button', { name: 'Додати в кошик' }).click();
  await expect(page.getByTestId('silpo-result')).toContainText('Готово');
  await page.reload();
  await expect(row(page, 'Рис')).toContainText('Уже в кошику: 3');

  // Disconnecting Silpo keeps the BuyAndCook sign-in and the plan.
  await page.getByRole('button', { name: 'Відключити акаунт Сільпо' }).click();
  await expect(page.getByRole('link', { name: 'Увійти в Сільпо' })).toBeVisible();
  await page.goto('/');
  await page.getByRole('button', { name: 'Відкрити список' }).click();
  await expect(page.getByTestId('plan-dishes')).toContainText('Плов');
  await page.getByRole('button', { name: 'Закрити' }).click();
  await page.getByRole('button', { name: 'Вийти' }).click();
  await expect(page).toHaveURL((url) => url.pathname === '/');
  await expect(page.getByRole('link', { name: 'Увійти' })).toBeVisible();
  await page.goto('/silpo');
  await expect(page).toHaveURL(/\/login/);
});
