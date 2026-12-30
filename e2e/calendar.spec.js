const { test, expect } = require('@playwright/test');
const { recipes } = require('../src/BuyAndCook.Mobile/wwwroot/data/recipes.json');

const plov = recipes.find((recipe) => recipe.id === 'plov-pork');
const borscht = recipes.find((recipe) => recipe.id === 'borscht-ua');
const password = 'Test-password-1';
const week = '/calendar?week=2026-12-30';
const lunch = 'обід, середа 30 грудня';

const ready = (page) => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
const range = (page) => page.locator('.ui-range');
const addButton = (page, slot) => page.getByRole('button', { name: `Додати: ${slot}`, exact: true });
const dish = (page, recipe) => page.locator('.ui-meal li').filter({ hasText: recipe.name });
const calendarLink = (page) => page.getByRole('link', { name: 'Календар', exact: true }).filter({ visible: true });

// DESIGN.md: no sideways scrolling, targets from 44px.
async function expectUiRules(page) {
  for (const width of [360, 700, 768, 1440]) {
    await page.setViewportSize({ width, height: 800 });
    const overflow = await page.evaluate(() => [document.documentElement, ...document.querySelectorAll('.ui-panel-scroll, .ui-meal')]
      .map((el) => el.scrollWidth - el.clientWidth));
    expect(Math.max(...overflow)).toBeLessThanOrEqual(0);

    const scope = (await page.getByRole('dialog').count()) ? page.getByRole('dialog') : page.locator('.ui');
    const targets = scope.locator('button, a.ui-btn, a.ui-link, a.ui-navlink, .ui-tabbar a, .ui-choices label').filter({ visible: true });
    expect(await targets.count()).toBeGreaterThan(0);
    const small = await targets.evaluateAll((elements) => elements
      .filter((el) => el.getBoundingClientRect().height < 43.9 || el.getBoundingClientRect().width < 43.9)
      .map((el) => `${el.textContent.trim() || el.getAttribute('aria-label')}: ${el.getBoundingClientRect().height}`));
    expect(small).toEqual([]);
  }
}

async function openAdd(page, slot, title) {
  await addButton(page, slot).click();
  const dialog = page.getByRole('dialog', { name: title });
  await expect(dialog).toBeVisible();
  return dialog;
}

// One account for the whole story: sign-in attempts are limited per minute.
test('a guest signs in and plans the week', async ({ page, request }) => {
  const email = `e2e-calendar-${Date.now()}@example.com`;
  await page.goto('/');
  await ready(page);
  await calendarLink(page).click();
  await expect(page).toHaveURL(/\/login\?ReturnUrl=%2Fcalendar$/);
  const form = page.locator('form[action="/account/register"]');
  await form.getByLabel('Email').fill(email);
  await form.getByLabel('Пароль').fill(password);
  await form.getByRole('button', { name: 'Зареєструватися' }).click();
  await expect(page).toHaveURL((url) => url.pathname === '/calendar');
  await ready(page);

  // The current week: today is marked by a word.
  await expect(page.getByRole('heading', { level: 1, name: 'Календар' })).toBeVisible();
  const today = page.locator('.ui-day[aria-current="date"]');
  await expect(today).toContainText('Сьогодні');
  await expect(page.getByText('Тиждень поки порожній. Додай першу страву.')).toBeVisible();
  await expect(page.locator('.ui-day')).toHaveCount(7);
  await page.setViewportSize({ width: 360, height: 800 });
  const weeks = page.getByRole('navigation', { name: 'Тижні' }).getByRole('link');
  await expect(weeks).toHaveText(['Попередній', 'Поточний', 'Наступний'], { useInnerText: true });
  expect(new Set(await weeks.evaluateAll((items) => items.map((el) => el.getBoundingClientRect().top))).size).toBe(1);
  await page.getByRole('button', { name: 'До сьогодні' }).click();
  await expect(today.locator('.ui-day-head')).toBeFocused();
  await expect(today.getByRole('heading', { level: 2 })).toBeInViewport();
  await expect(page.locator('.ui-tabbar > *')).toHaveText(['Рецепти', 'Календар', 'Список', 'Збережені']);
  expect(new Set(await page.locator('.ui-tabbar > *').evaluateAll((items) => items.map((el) => el.getBoundingClientRect().top))).size).toBe(1);
  await page.setViewportSize({ width: 700, height: 800 });
  await expect(page.locator('.ui-header-nav a')).toHaveText(['Рецепти', 'Календар', 'Список', 'Збережені']);
  expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0);
  await page.setViewportSize({ width: 1440, height: 900 });

  // Another week lives in the address; the New Year week crosses the months.
  await page.goto(week);
  await ready(page);
  await expect(range(page)).toHaveText('28 грудня 2026 – 3 січня 2027');
  await page.getByRole('link', { name: 'Наступний тиждень' }).click();
  await expect(page).toHaveURL(/week=2027-01-04$/);
  await expect(range(page)).toHaveText(/^4 січня( 2027)? – 10 січня( 2027)?$/);
  await page.getByRole('link', { name: 'Попередній тиждень' }).click();
  await expect(range(page)).toHaveText('28 грудня 2026 – 3 січня 2027');
  await page.getByRole('link', { name: 'Поточний тиждень' }).click();
  await expect(page).toHaveURL((url) => url.pathname === '/calendar' && url.search === '');
  await expect(today).toHaveCount(1);
  const current = await range(page).textContent();
  await page.goto('/calendar?week=nonsense');
  await ready(page);
  await expect(range(page)).toHaveText(current);

  // Add by searching for a product; the default is two servings.
  await page.goto(week);
  await ready(page);
  let dialog = await openAdd(page, lunch, 'Обід, середа 30 грудня');
  const submit = dialog.getByRole('button', { name: 'Додати в календар' });
  await expect(submit).toBeDisabled();
  await dialog.getByLabel('Страва або продукт').fill('підчеревина');
  await expect(dialog.getByRole('radio')).toHaveCount(1);
  await dialog.getByRole('radio', { name: plov.name }).check();
  await expect(dialog.getByRole('group', { name: 'Порції' })).toContainText('2 порції');
  await dialog.getByRole('button', { name: 'Більше порцій' }).click();
  await dialog.getByRole('button', { name: 'Більше порцій' }).click();
  await expectUiRules(page);
  await submit.click();
  await expect(dialog).toBeHidden();
  await expect(dish(page, plov)).toContainText('4 порції');
  await expect(dish(page, plov).getByRole('link', { name: plov.name })).toHaveAttribute('href', `/?recipe=${plov.id}`);
  await page.reload();
  await ready(page);
  await expect(dish(page, plov)).toContainText('4 порції');

  // The same dish again: shown with its servings, saving updates it.
  dialog = await openAdd(page, lunch, 'Обід, середа 30 грудня');
  await expect(dialog.getByRole('listitem').filter({ hasText: plov.name })).toContainText('Уже в цьому прийомі їжі: 4 порції');
  await dialog.getByRole('radio', { name: plov.name }).check();
  await expect(dialog.getByRole('group', { name: 'Порції' })).toContainText('4 порції');
  await dialog.getByRole('button', { name: 'Менше порцій' }).click();
  await dialog.getByRole('button', { name: 'Зберегти порції' }).click();
  await expect(dialog).toBeHidden();
  await expect(page.locator('.ui-meal li')).toHaveCount(1);
  await expect(dish(page, plov)).toContainText('3 порції');

  // Change with the keyboard: the focus stays on the button.
  const about = `${plov.name}, ${lunch}`;
  const more = page.getByRole('button', { name: `Більше порцій: ${about}` });
  await more.focus();
  await page.keyboard.press('Enter');
  await expect(dish(page, plov)).toContainText('4 порції');
  await expect(more).toBeFocused();
  await page.getByRole('button', { name: `Менше порцій: ${about}` }).click();
  await expect(dish(page, plov)).toContainText('3 порції');
  // Presses in a row all count.
  await more.press('Enter');
  await more.press('Enter');
  await more.press('Enter');
  await expect(dish(page, plov)).toContainText('6 порцій');
  await page.reload();
  await ready(page);
  await expect(dish(page, plov)).toContainText('6 порцій');
  await expectUiRules(page);

  await page.getByRole('button', { name: `Прибрати: ${about}` }).click();
  await expect(page.locator('.ui-meal li')).toHaveCount(0);
  await expect(addButton(page, lunch)).toBeFocused();
  await page.reload();
  await ready(page);
  await expect(page.getByText('Тиждень поки порожній. Додай першу страву.')).toBeVisible();

  // A write that the database refuses: the account is gone while the page is still open.
  dialog = await openAdd(page, lunch, 'Обід, середа 30 грудня');
  await dialog.getByRole('radio', { name: borscht.name }).check();
  await dialog.getByRole('button', { name: 'Додати в календар' }).click();
  await expect(dish(page, borscht)).toContainText('2 порції');
  const login = await request.post('/api/auth/login', { data: { email, password } });
  const headers = { Authorization: `Bearer ${(await login.json()).accessToken}` };
  expect((await request.delete('/api/account', { headers })).status()).toBe(204);

  dialog = await openAdd(page, lunch, 'Обід, середа 30 грудня');
  await dialog.getByRole('radio', { name: plov.name }).check();
  await dialog.getByRole('button', { name: 'Додати в календар' }).click();
  await expect(dialog.getByRole('alert')).toHaveText('Не вдалося додати страву. Спробуй ще раз.');
  await expect(dialog.getByRole('radio', { name: plov.name })).toBeChecked();
  await expect(dish(page, plov)).toHaveCount(0);
  await page.keyboard.press('Escape');
  // The reload after the failure shows what the store has now: nothing.
  await expect(page.locator('.ui-meal li')).toHaveCount(0);
});
