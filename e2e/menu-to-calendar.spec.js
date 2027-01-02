const { test, expect } = require('@playwright/test');
const { register } = require('./account');
const { recipes } = require('../src/BuyAndCook.Mobile/wwwroot/data/recipes.json');

const borscht = recipes.find((recipe) => recipe.id === 'borscht-ua');
const ready = (page) => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
const submit = (page) => page.getByRole('button', { name: 'Додати в календар' });
const listBox = (page) => page.getByRole('checkbox', { name: 'Додати ці дні до списку покупок' });
const show = (page) => page.getByRole('button', { name: 'Показати, що зміниться' });
const status = (page) => page.locator('.ui-moved');
const dishes = (page) => page.locator('.ui-meal li');
const STEP = '/menus/home-week/calendar';
// The year is named only when it is not the current one in Kyiv.
const in2027 = new Intl.DateTimeFormat('en', { timeZone: 'Europe/Kyiv', year: 'numeric' }).format(new Date()) === '2027' ? '' : ' 2027';

// DESIGN.md: no sideways scrolling, targets from 44px, at most one lime button.
async function expectUiRules(page) {
  const { width, height } = page.viewportSize();
  for (const tried of [320, width]) {
    await page.setViewportSize({ width: tried, height });
    expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0);
    // A checkbox is pressed by its label.
    const small = await page.locator('.ui').locator('a, button, input:not([type="checkbox"]):not([type="hidden"]), label.ui-tick')
      .filter({ visible: true }).evaluateAll((elements) => elements
        .filter((el) => el.getBoundingClientRect().height < 43.9 || el.getBoundingClientRect().width < 43.9)
        .map((el) => el.outerHTML));
    expect(small).toEqual([]);
  }
  await expect(page.getByRole('heading', { level: 1 })).toHaveCount(1);
  expect(await page.locator('.ui-btn-lime').filter({ visible: true }).count()).toBeLessThanOrEqual(1);
}

for (const width of [360, 1440]) {
  test(`a guest signs in on the way and the week gets what the preview said at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 800 });
    await page.goto('/menus/home-week');
    await expectUiRules(page);
    await page.getByRole('link', { name: 'Додати в календар' }).click();
    await expect(page).toHaveURL(/\/login\?ReturnUrl=%2Fmenus%2Fhome-week%2Fcalendar$/);
    const form = page.locator('form[action="/account/register"]');
    await form.getByLabel('Email').fill(`e2e-${Date.now()}-${Math.random().toString(36).slice(2)}@example.com`);
    await form.getByLabel('Пароль').fill('Test-password-1');
    await form.getByRole('button', { name: 'Зареєструватися' }).click();
    await expect(page).toHaveURL((url) => url.pathname === STEP);

    // Next week and two servings, until asked otherwise.
    await expect(page.getByLabel('Порції для всіх страв')).toHaveValue('2');
    await page.getByLabel('Будь-яка дата тижня').fill('2027-03-10');
    await page.getByLabel('Порції для всіх страв').fill('4');
    await show(page).click();
    await expect(page).toHaveURL(/week=2027-03-10&servings=4$/);
    await expect(page.getByRole('heading', { name: `8 березня – 14 березня${in2027}` })).toBeVisible();
    const said = await page.getByText(/^Додамо \d+/).textContent();
    const count = Number(said.match(/\d+/)[0]);
    expect(count).toBeGreaterThan(0);
    await expect(listBox(page)).not.toBeChecked();
    await expectUiRules(page);

    await submit(page).click();
    await ready(page);
    await expect(status(page)).toContainText(`Додано ${count} `);
    await expect(status(page).getByRole('link', { name: 'Відкрити список' })).toHaveCount(0);
    await expect(page).toHaveURL(/\/calendar\?week=2027-03-08$/);
    await expect(dishes(page)).toHaveCount(count);
    await expect(page.locator('.ui-stepper > span').filter({ hasText: '4 порції' })).toHaveCount(count);

    // Back shows the step as it is now: nothing left to add.
    await page.goBack();
    await expect(page).toHaveURL((url) => url.pathname === STEP);
    await expect(page.getByText('усі доступні страви меню вже є в цьому тижні')).toBeVisible();
    await expect(submit(page)).toBeDisabled();
    await expect(listBox(page)).toBeDisabled();
    await expectUiRules(page);
  });

  test(`what is there stays, the days go on the list and a repeat adds nothing at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 800 });
    await register(page);
    await page.goto(`${STEP}?week=2027-03-08&servings=2`);
    const lines = await page.locator('.ui-preview').textContent();
    expect(lines).not.toContain('інша страва');
    await submit(page).click();
    await ready(page);
    // The sample menu has six dishes.
    await expect(dishes(page)).toHaveCount(6);
    const count = 6;

    // Monday's dish gets its own servings; Wednesday's is replaced by another one.
    const monday = page.locator('.ui-day').first();
    await monday.getByRole('button', { name: /^Більше порцій:/ }).click();
    await expect(monday.locator('.ui-stepper > span').filter({ hasText: '3 порції' })).toHaveCount(1);
    const wednesday = page.locator('.ui-day').nth(2);
    await wednesday.getByRole('button', { name: /^Прибрати:/ }).click();
    await expect(dishes(page)).toHaveCount(count - 1);
    await wednesday.getByRole('button', { name: /^Додати: обід/ }).click();
    const dialog = page.getByRole('dialog');
    await dialog.locator('label', { hasText: borscht.name }).click();
    await dialog.getByRole('button', { name: 'Додати в календар' }).click();
    await expect(dialog).toBeHidden();
    await expect(dishes(page)).toHaveCount(count);

    await page.goto(`${STEP}?week=2027-03-10&servings=5`);
    await expect(page.getByText('Додамо 1 страву:')).toBeVisible();
    await expect(page.getByText('Уже є в цьому прийомі їжі, порції не зміняться:')).toBeVisible();
    await expect(page.locator('.ui-preview li').filter({ hasText: '3 порції' })).toHaveCount(1);
    await expect(page.getByText('залишаться обидві')).toBeVisible();
    await expect(page.getByText('Вони теж потраплять у список')).toBeVisible();
    await expect(page.getByText('Продукти рахуємо на ці порції. Якщо в рецепті порції не вказані, беремо весь рецепт.')).toBeVisible();
    await page.getByText('Додати ці дні до списку покупок').click();
    await expect(listBox(page)).toBeChecked();
    await expectUiRules(page);
    // The same form is sent twice: from this tab and from one that was opened before the first press.
    const second = await page.context().newPage();
    await second.goto(page.url());
    await second.getByText('Додати ці дні до списку покупок').click();
    await submit(page).click();
    await ready(page);
    await expect(status(page)).toContainText('Додано 1 страву. 5 страв уже було. Дні меню є в списку покупок.');
    await expect(status(page).getByRole('link', { name: 'Відкрити список' })).toHaveAttribute('href', '/?list=1');
    await submit(second).click();
    await ready(second);
    await expect(status(second)).toContainText('Нових страв немає');
    await expect(dishes(second)).toHaveCount(count + 1);
    await second.close();
    await page.reload();
    await ready(page);
    await expect(dishes(page)).toHaveCount(count + 1);
    await expect(page.getByRole('button', { name: /^День у списку:/ }).first()).toBeVisible();
    await expect(monday.locator('.ui-stepper > span').filter({ hasText: '3 порції' })).toHaveCount(1);

    await page.getByRole('navigation', { name: 'Розділи' }).getByRole('link', { name: 'Список' }).filter({ visible: true }).click();
    await expect(page.getByRole('dialog', { name: 'Список покупок' }).getByTestId('list-days')).toBeAttached();
    // A phone folds the days away.
    const fold = page.getByRole('dialog', { name: 'Список покупок' }).locator('button.ui-chosen');
    if (await fold.isVisible()) await fold.click();
    await expect(page.getByRole('dialog', { name: 'Список покупок' }).getByTestId('list-days')).toBeVisible();

    await page.goto(`${STEP}?week=2027-03-08`);
    await expect(submit(page)).toBeDisabled();
  });
}

for (const width of [360, 1440]) {
  test(`changed values are shown before anything is added at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 800 });
    await register(page);
    await page.goto(`${STEP}?week=2027-03-08&servings=2`);
    await expect(page.getByRole('listitem').filter({ hasText: `вечеря, понеділок 8 березня: ${borscht.name}` })).toBeVisible();
    await expect(page.getByText('Ці дні: понеділок 8 березня, вівторок 9 березня,')).toBeVisible();

    // Enter in a field previews.
    await page.getByLabel('Порції для всіх страв').fill('3');
    await page.getByLabel('Порції для всіх страв').press('Enter');
    await expect(page).toHaveURL(/week=2027-03-08&servings=3$/);
    await expect(page.getByText('3 порції на кожну страву.')).toBeVisible();

    await page.getByLabel('Будь-яка дата тижня').fill('2027-03-17');
    await page.getByLabel('Порції для всіх страв').fill('5');
    await page.getByText('Додати ці дні до списку покупок').click();
    await submit(page).click();
    await expect(page).toHaveURL(/week=2027-03-17&servings=5&list=1&changed=1$/);
    const message = page.getByRole('alert').filter({ hasText: 'ще нічого не додано' });
    await expect(message).toBeInViewport();
    await expect(page.getByRole('heading', { name: `15 березня – 21 березня${in2027}` })).toBeVisible();
    await expect(listBox(page)).toBeChecked();
    await expectUiRules(page);
    const other = await page.context().newPage();
    await other.goto('/calendar?week=2027-03-15');
    await ready(other);
    await expect(other.getByText('Тиждень поки порожній.')).toBeVisible();
    await other.close();

    await submit(page).click();
    await ready(page);
    await expect(page).toHaveURL(/\/calendar\?week=2027-03-15$/);
    await expect(dishes(page)).toHaveCount(6);
    await expect(page.locator('.ui-stepper > span').filter({ hasText: '5 порцій' })).toHaveCount(6);
  });
}

test('a bad week or number of servings is said and nothing is offered', async ({ page }) => {
  await register(page);
  await page.goto(`${STEP}?week=1999-01-01`);
  await expect(page.getByRole('alert')).toHaveText('Вибери дату тижня, починаючи з 2000 року.');
  await expect(submit(page)).toHaveCount(0);
  await page.goto(`${STEP}?servings=50`);
  await expect(page.getByRole('alert')).toHaveText('Порцій має бути від 1 до 20.');
  await expect(submit(page)).toHaveCount(0);
});
