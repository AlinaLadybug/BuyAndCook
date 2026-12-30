const { test, expect } = require('@playwright/test');
const { register } = require('./account');

test.skip(process.env.SILPO_API_STUB !== 'true', 'Ends on the cart page, which only runs on the stub');

const week = '/calendar?week=2026-12-30';
const note = 'Порції в рецепті не вказані, тому пораховано весь рецепт: Сирники.';

const ready = (page) => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
const list = (page) => page.getByTestId('shopping-list');
const tomatoes = (page) => list(page).getByRole('listitem').filter({ has: page.locator('.ui-product', { hasText: 'Помідори' }) });
const tick = (page) => list(page).getByRole('checkbox', { name: 'Помідори', exact: true });

async function openList(page) {
  await page.goto('/?list=1');
  await ready(page);
  await expect(page.getByRole('dialog', { name: 'Список покупок' })).toBeVisible();
}

async function changeServings(page, button, times, shown) {
  await page.goto(week);
  await ready(page);
  const stepper = page.getByRole('button', { name: new RegExp(`^${button} порцій: Грецький салат`) });
  for (let i = 0; i < times; i++) await stepper.click();
  await expect(stepper.locator('..')).toContainText(shown);
}

test('the list counts a dish of a calendar day for its servings', async ({ page, request }, info) => {
  test.setTimeout(120000);
  const account = await register(page);
  const login = await request.post('/api/auth/login', { data: account });
  const headers = { Authorization: `Bearer ${(await login.json()).accessToken}` };
  // The salad is written for 4 servings, the syrnyky for no known number.
  for (const slot of ['2026-12-30/lunch/greek-salad', '2026-12-30/breakfast/syrnyky']) {
    expect((await request.put(`/api/calendar/${slot}`, { headers, data: { servings: 4 } })).status()).toBe(204);
  }
  expect((await request.put('/api/list-days/2026-12-30', { headers })).status()).toBe(204);

  await openList(page);
  await expect(tomatoes(page)).toContainText('3 шт');
  await expect(page.getByText(note)).toHaveCount(1);
  await tick(page).click();
  await expect(tick(page)).toBeChecked();

  // More servings: more to buy, and the ticked line is open again.
  await changeServings(page, 'Більше', 4, '8 порцій');
  await openList(page);
  await expect(tomatoes(page)).toContainText('6 шт');
  await expect(tick(page)).toBeEnabled();
  await expect(tick(page)).not.toBeChecked();

  await changeServings(page, 'Менше', 7, '1 порція');
  await openList(page);
  await expect(tomatoes(page)).toContainText('0,75 шт');
  // Less than what was bought when it was ticked.
  await expect(tick(page)).toBeChecked();
  await expect(page.getByRole('button', { name: 'Скопіювати' })).toHaveAttribute('data-copy', new RegExp(`Огірки: 0,75 шт[\\s\\S]*\\n\\n${note}$`));
  await page.emulateMedia({ media: 'print' });
  await expect(page.getByText(note)).toBeVisible();
  await page.emulateMedia({ media: 'screen' });

  for (const width of [320, 360, 768, 1440]) {
    await page.setViewportSize({ width, height: 800 });
    await page.getByText(note).scrollIntoViewIfNeeded();
    await expect(page.getByText(note)).toBeInViewport();
    expect(await page.locator('.ui-list-panel .ui-panel-scroll').evaluate((el) => el.scrollWidth - el.clientWidth)).toBeLessThanOrEqual(0);
    await page.screenshot({ path: info.outputPath(`list-${width}.png`) });
  }

  await page.getByRole('button', { name: 'Зібрати кошик у Сільпо' }).click();
  await expect(page.getByText(note)).toBeVisible();
  await page.getByRole('link', { name: 'Увійти в Сільпо' }).click();
  await page.getByLabel('Адреса з номером будинку').fill('Київ, Тестова, 1');
  await page.getByRole('button', { name: 'Знайти' }).click();
  await page.getByRole('button', { name: 'Обрати', exact: true }).click();
  await page.getByRole('button', { name: 'Доставка додому' }).click();
  await page.getByRole('button', { name: 'Підтвердити час' }).click();
  await expect(page.getByTestId('silpo-row').filter({ has: page.locator('strong', { hasText: /^Помідори$/ }) })).toContainText('за рецептом 0,75 шт');
});
