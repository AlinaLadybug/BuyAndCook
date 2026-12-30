const { test, expect } = require('@playwright/test');
const { register, activate } = require('./account');

const wednesday = 'середа 30 грудня';
const week = '/calendar?week=2026-12-30';

const ready = (page) => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
const day = (page, title) => page.locator('.ui-day').filter({ has: page.getByRole('heading', { name: title }) });
const addDay = (page, when) => page.getByRole('button', { name: `Додати день у список: ${when}`, exact: true });
const listedDay = (page, when) => page.getByRole('button', { name: `День у списку: ${when}`, exact: true });
const listPanel = (page) => page.getByRole('dialog', { name: 'Список покупок' });
const listDays = (page) => page.getByTestId('list-days').getByRole('listitem');
const products = (page) => page.getByTestId('shopping-list').getByRole('listitem');
const product = (page, name) => products(page).filter({ has: page.locator('.ui-product', { hasText: name }) });

// DESIGN.md: no sideways scrolling, targets from 44px.
async function expectUiRules(page, scope) {
  for (const width of [360, 768, 1440]) {
    await page.setViewportSize({ width, height: 900 });
    const overflow = await page.evaluate(() => [document.documentElement, ...document.querySelectorAll('.ui-panel-scroll, .ui-day-head')]
      .map((el) => el.scrollWidth - el.clientWidth));
    expect(Math.max(...overflow)).toBeLessThanOrEqual(0);

    const targets = scope.locator('button, a.ui-btn, a.ui-link, a.ui-navlink, summary').filter({ visible: true });
    expect(await targets.count()).toBeGreaterThan(0);
    const small = await targets.evaluateAll((elements) => elements
      .filter((el) => el.getBoundingClientRect().height < 43.9 || el.getBoundingClientRect().width < 43.9)
      .map((el) => `${el.textContent.trim() || el.getAttribute('aria-label')}: ${el.getBoundingClientRect().height}`));
    expect(small).toEqual([]);
  }
}

async function openList(page) {
  await page.goto('/?list=1');
  await ready(page);
  await expect(listPanel(page)).toBeVisible();
}

test('puts a calendar day on the shopping list and takes it off', async ({ page, request }) => {
  test.setTimeout(120000);
  const account = await register(page);
  const login = await request.post('/api/auth/login', { data: account });
  const headers = { Authorization: `Bearer ${(await login.json()).accessToken}` };
  for (const slot of ['2026-12-30/breakfast/syrnyky', '2026-12-30/lunch/greek-salad', '2026-12-30/dinner/syrnyky', '2026-12-31/lunch/borscht-ua']) {
    expect((await request.put(`/api/calendar/${slot}`, { headers, data: { servings: 2 } })).status()).toBe(204);
  }

  // Only days with dishes offer the button.
  await page.goto(week);
  await ready(page);
  await expect(day(page, /30 грудня/).getByRole('button', { name: /день у список/i })).toHaveCount(1);
  await expect(day(page, /29 грудня/).getByRole('button', { name: /день у список/i })).toHaveCount(0);

  await addDay(page, wednesday).focus();
  await page.keyboard.press('Enter');
  const added = listedDay(page, wednesday);
  await expect(added).toHaveAttribute('aria-pressed', 'true');
  await expect(added).toBeFocused();
  const status = day(page, /30 грудня/).getByRole('status');
  await expect(status).toHaveText(/^До списку додано \d+ продукт(и|ів)?$/);
  const count = Number((await status.textContent()).match(/\d+/)[0]);

  // A double click adds once.
  await addDay(page, 'четвер 31 грудня').dblclick();
  await expect(listedDay(page, 'четвер 31 грудня')).toHaveAttribute('aria-pressed', 'true');
  await expectUiRules(page, page.locator('.ui'));

  await page.reload();
  await ready(page);
  await expect(listedDay(page, 'четвер 31 грудня')).toHaveAttribute('aria-pressed', 'true');
  // Removing the last dish takes the day off the list.
  await page.getByRole('button', { name: /^Прибрати: Борщ/ }).click();
  await expect(day(page, /31 грудня/).getByRole('button', { name: /день у список|День у списку/ })).toHaveCount(0);
  expect((await (await request.get('/api/list-days', { headers })).json()).dates).toEqual(['2026-12-30']);

  // Only days, no planned dishes: the counters, the list and the cart button work.
  await page.goto('/');
  await ready(page);
  await expect(page.locator('.ui-count')).toHaveText('3');
  await expect(page.getByTestId('plan-bar')).toContainText(`3 страви, ${count} продукт`);
  await page.getByTestId('plan-bar').getByRole('button', { name: 'Відкрити список' }).click();
  await expect(listDays(page)).toHaveText(['Середа, 30 грудня: Сирники, Грецький салат, Сирники']);
  await expect(page.getByTestId('plan-dishes')).toHaveCount(0);
  await expect(products(page)).toHaveCount(count);
  await expect(product(page, 'Яйце')).toContainText('2 шт');
  // The salad is for 4 servings, the day takes 2.
  await expect(product(page, 'Помідори')).toContainText('1,5 шт');
  await expect(listPanel(page).getByText('Дні беруться з календаря')).toHaveCount(1);
  expect((await (await request.get('/api/shopping-list', { headers })).json()).items).toHaveLength(count);

  await page.getByRole('button', { name: 'Зібрати кошик у Сільпо' }).click();
  await expect(page.getByText('Рецепти: Сирники, Грецький салат', { exact: true })).toBeVisible();
  await page.getByRole('link', { name: 'Увійти в Сільпо' }).click();
  await page.getByLabel('Адреса з номером будинку').fill('Київ, Тестова, 1');
  await page.getByRole('button', { name: 'Знайти' }).click();
  await page.getByRole('button', { name: 'Обрати', exact: true }).click();
  await page.getByRole('button', { name: 'Доставка додому' }).click();
  await page.getByRole('button', { name: 'Підтвердити час' }).click();
  const row = (name) => page.getByTestId('silpo-row').filter({ has: page.locator('strong', { hasText: new RegExp(`^${name}$`) }) });
  await expect(row('Яйця')).toContainText('за рецептом 2 шт');
  await expect(row('Помідори')).toContainText('за рецептом 1,5 шт');

  // A planned dish that is also in a listed day is bought twice.
  await page.goto('/');
  await ready(page);
  await page.getByTestId('recipe-card').filter({ hasText: 'Грецький салат' }).getByRole('button', { name: /^Додати: / }).click();
  await expect(page.locator('.ui-count')).toHaveText('4');
  await openList(page);
  await expect(product(page, 'Помідори')).toContainText('4,5 шт');
  await expect(product(page, 'Помідори').getByRole('button')).toHaveText(['Грецький салат']);
  await expectUiRules(page, listPanel(page));

  // The list follows the calendar.
  expect((await request.delete('/api/calendar/2026-12-30/dinner/syrnyky', { headers })).status()).toBe(204);
  await openList(page);
  await expect(listDays(page)).toHaveText(['Середа, 30 грудня: Сирники, Грецький салат']);
  await expect(product(page, 'Яйце')).toContainText('1 шт');

  // Off the list from the calendar.
  await page.goto(week);
  await ready(page);
  await activate(listedDay(page, wednesday));
  await expect(addDay(page, wednesday)).toHaveAttribute('aria-pressed', 'false');
  await expect(addDay(page, wednesday)).toBeFocused();
  await openList(page);
  await expect(page.getByTestId('list-days')).toHaveCount(0);
  await expect(product(page, 'Яйце')).toHaveCount(0);
  await expect(product(page, 'Помідори')).toContainText('3 шт');

  // And from the list panel.
  await page.goto(week);
  await ready(page);
  await addDay(page, wednesday).click();
  await expect(listedDay(page, wednesday)).toBeVisible();
  await openList(page);
  await listPanel(page).getByRole('button', { name: 'Прибрати зі списку: середа, 30 грудня' }).click();
  await expect(page.getByTestId('list-days')).toHaveCount(0);
  await expect(product(page, 'Помідори')).toContainText('3 шт');
  await expect(listPanel(page).getByRole('heading', { name: 'Список покупок' })).toBeFocused();
  await page.goto(week);
  await ready(page);
  await expect(addDay(page, wednesday)).toHaveAttribute('aria-pressed', 'false');

  // Added on another device: nothing is new here.
  expect((await request.put('/api/list-days/2026-12-30', { headers })).status()).toBe(204);
  await addDay(page, wednesday).click();
  await expect(listedDay(page, wednesday)).toHaveAttribute('aria-pressed', 'true');
  await expect(day(page, /30 грудня/).getByRole('status')).toHaveText('Список продуктів не змінився.');

  // The panel reads the list again each time it is opened.
  await page.goto('/');
  await ready(page);
  expect((await request.delete('/api/list-days/2026-12-30', { headers })).status()).toBe(204);
  const open = page.getByTestId('plan-bar').getByRole('button', { name: 'Відкрити список' });
  await open.click();
  await expect(page.getByTestId('list-days')).toHaveCount(0);
  await expect(product(page, 'Яйце')).toHaveCount(0);
  await page.keyboard.press('Escape');
  expect((await request.put('/api/list-days/2026-12-30', { headers })).status()).toBe(204);
  await open.click();
  await expect(listDays(page)).toHaveText(['Середа, 30 грудня: Сирники, Грецький салат']);
  await expect(product(page, 'Яйце')).toContainText('1 шт');

  // Taken off the list on another device: removing a dish here does not claim that the day is still listed.
  await page.goto(week);
  await ready(page);
  await expect(listedDay(page, wednesday)).toBeVisible();
  expect((await request.delete('/api/list-days/2026-12-30', { headers })).status()).toBe(204);
  await page.getByRole('button', { name: `Прибрати: Сирники, сніданок, ${wednesday}` }).click();
  await expect(addDay(page, wednesday)).toHaveAttribute('aria-pressed', 'false');
  await expect(page.getByRole('button', { name: `Додати: сніданок, ${wednesday}` })).toBeFocused();
});
