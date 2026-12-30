const { test, expect } = require('@playwright/test');
const { register } = require('./account');

test.skip(process.env.SILPO_API_STUB !== 'true', 'The cart flow writes to a real cart; it only runs on the stub');

// DESIGN.md: no sideways scrolling, targets from 44px, at most one lime button.
async function expectUiRules(page, state) {
  for (const width of [320, 360, 768, 1440]) {
    await page.setViewportSize({ width, height: 800 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth), `${state} ${width}`).toBeLessThanOrEqual(0);

    // A checkbox is hit through its label.
    const small = await page.locator('.ui').locator('a, button, select, summary, input:not([type="checkbox"]):not([type="hidden"]), label:has(input[type="checkbox"])')
      .filter({ visible: true })
      .evaluateAll((elements) => elements
        .filter((el) => el.getBoundingClientRect().height < 43.9 || el.getBoundingClientRect().width < 43.9)
        .map((el) => el.outerHTML.slice(0, 120)));
    expect(small, `${state} ${width}`).toEqual([]);
    expect(await page.locator('.ui-btn-lime').filter({ visible: true }).count(), `${state} ${width}`).toBeLessThanOrEqual(1);
  }
}

test('the Silpo page follows the UI rules in every state', async ({ page }) => {
  page.setDefaultTimeout(10000);
  await register(page);

  await page.goto('/silpo');
  await page.getByRole('link', { name: 'Увійти в Сільпо' }).waitFor();
  await expectUiRules(page, 'nothing planned, not connected');
  await page.goto('/silpo/connect');
  await expect(page.getByRole('heading', { name: 'Спершу обери рецепт' })).toBeVisible();
  await expectUiRules(page, 'nothing planned');
  await page.getByRole('button', { name: 'Відключити акаунт Сільпо' }).click();

  await page.goto('/');
  await page.getByTestId('recipe-card').filter({ hasText: 'Плов' }).getByRole('button', { name: 'Додати: Плов' }).click();
  await expect(page.getByTestId('plan-bar')).toBeVisible();
  await page.goto('/silpo');
  await page.getByRole('link', { name: 'Увійти в Сільпо' }).waitFor();
  await expect(page.getByRole('heading', { level: 1, name: 'Кошик Сільпо' })).toBeFocused();
  await expectUiRules(page, 'sign in to Silpo');
  await page.getByRole('link', { name: 'Увійти в Сільпо' }).click();

  await page.getByLabel('Адреса з номером будинку').fill('Київ, Тестова, 1');
  await page.getByRole('button', { name: 'Знайти' }).click();
  await page.getByRole('button', { name: 'Обрати', exact: true }).waitFor();
  await expectUiRules(page, 'address');
  await page.getByRole('button', { name: 'Обрати', exact: true }).click();
  await page.getByRole('button', { name: 'Самовивіз' }).click();
  await page.getByRole('button', { name: 'Обрати магазин' }).click();
  await page.getByRole('button', { name: 'Підтвердити час' }).waitFor();
  await expectUiRules(page, 'pickup slots');
  await page.getByRole('button', { name: 'Доставка додому' }).click();
  await expect(page.getByRole('button', { name: 'Доставка додому' })).toHaveAttribute('aria-pressed', 'true');
  await expectUiRules(page, 'delivery slots');
  await page.getByRole('button', { name: 'Підтвердити час' }).click();

  await page.getByTestId('silpo-row').first().waitFor();
  await page.getByTestId('silpo-row').first().getByText('Шукати інакше').click();
  await expectUiRules(page, 'products');
  await page.getByRole('button', { name: 'Змінити' }).click();
  await page.getByRole('button', { name: 'Скасувати' }).waitFor();
  await expectUiRules(page, 'changing delivery');
  await page.getByRole('button', { name: 'Скасувати' }).click();
  await page.getByRole('button', { name: 'Додати в кошик' }).click();
  await expect(page.getByTestId('silpo-result')).toContainText('Готово');
  await expectUiRules(page, 'result');

  await page.reload();
  await page.getByTestId('silpo-row').first().waitFor();
  await expectUiRules(page, 'already in the cart');

  // A connected page goes on to read the cart, which clears the sign-in error.
  await page.getByRole('button', { name: 'Відключити акаунт Сільпо' }).click();
  await page.getByRole('link', { name: 'Увійти в Сільпо' }).waitFor();
  await page.goto('/silpo?error=unavailable');
  await expect(page.getByRole('alert')).toContainText('Сільпо зараз не відповідає');
  await expectUiRules(page, 'error');
});
