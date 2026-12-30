const { test, expect } = require('@playwright/test');
const { register } = require('./account');
const { recipes } = require('../src/BuyAndCook.Mobile/wwwroot/data/recipes.json');

const sample = (id) => recipes.find((recipe) => recipe.id === id);
const mlynci = sample('mlynci-milk'); // 6 servings, 90 minutes
const borscht = sample('borscht-ua'); // servings and time unknown
const note = 'Ці порції лише для перегляду рецепта. Порції для списку покупок задаються в календарі.';

const stepsNote = 'Кількість у кроках не перераховано: вона на 6 порцій, як у рецепті.';

async function openRecipe(page, recipe) {
  await page.goto(`/?recipe=${recipe.id}`);
  await page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
  const panel = page.getByRole('dialog', { name: recipe.name });
  await expect(panel).toBeVisible();
  return panel;
}

const amount = (panel, name) => panel.locator('.ui-rows li').filter({ has: panel.page().getByText(name, { exact: true }) }).locator('span').last();
const stepper = (panel) => panel.getByRole('group', { name: 'Порції' });
const fewer = (panel) => panel.getByRole('button', { name: 'Менше порцій' });
const more = (panel) => panel.getByRole('button', { name: 'Більше порцій' });
const back = (panel) => panel.getByRole('button', { name: 'Як у рецепті (6)' });
const amounts = (panel) => panel.locator('.ui-rows li').allInnerTexts();

async function paper(page) {
  await page.emulateMedia({ media: 'print' });
  const text = await page.locator('body').innerText();
  await page.emulateMedia({ media: 'screen' });
  return text;
}

for (const width of [360, 1440]) {
  test(`a guest changes the servings and brings them back at ${width}px`, async ({ page }, info) => {
    await page.setViewportSize({ width, height: 900 });
    const panel = await openRecipe(page, mlynci);
    const original = await amounts(panel);
    await expect(panel.getByText('1 год 30 хв', { exact: true })).toBeVisible();
    await expect(stepper(panel).getByRole('status')).toHaveText('6 порцій');
    await expect(back(panel)).toHaveCount(0);
    await expect(panel.getByText(note)).toHaveCount(0);

    await more(panel).click();
    await expect(stepper(panel).getByRole('status')).toHaveText('7 порцій');
    await expect(amount(panel, 'Борошно')).toHaveText('≈233,33 г');
    await expect(amount(panel, 'Яйця')).toHaveText('3,5 шт');
    await expect(panel.getByText(note)).toBeVisible();

    // The keyboard: six presses down to one serving.
    await fewer(panel).focus();
    for (let i = 0; i < 6; i++) await page.keyboard.press('Enter');
    await expect(stepper(panel).getByRole('status')).toHaveText('1 порція');
    await expect(fewer(panel)).toHaveAttribute('aria-disabled', 'true');
    await expect(amount(panel, 'Молоко')).toHaveText('≈83,33 мл');
    for (const button of [fewer(panel), more(panel), back(panel)]) {
      expect((await button.boundingBox()).height).toBeGreaterThanOrEqual(43.9);
    }
    await expect(panel.locator('.ui-btn-lime')).toHaveCount(1);
    await page.screenshot({ path: info.outputPath(`servings-changed-${width}.png`) });

    await back(panel).click();
    await expect(fewer(panel)).toBeFocused();
    expect(await amounts(panel)).toEqual(original);
    await expect(panel.getByText(note)).toHaveCount(0);
  });
}

test('goes to 20 and back from the written amounts', async ({ page }) => {
  const panel = await openRecipe(page, mlynci);
  const original = await amounts(panel);
  for (let servings = 7; servings <= 20; servings++) {
    await more(panel).click();
    await expect(stepper(panel).getByRole('status')).toContainText(String(servings));
  }
  await expect(more(panel)).toHaveAttribute('aria-disabled', 'true');
  await expect(amount(panel, 'Молоко')).toHaveText(/^≈1\s666,67 мл$/);
  for (let servings = 19; servings >= 6; servings--) {
    await fewer(panel).click();
    await expect(stepper(panel).getByRole('status')).toContainText(String(servings));
  }
  expect(await amounts(panel)).toEqual(original);
});

test('prints the chosen amounts and keeps the plain address', async ({ page }) => {
  await page.addInitScript(() => { window.print = () => { window.printed = (window.printed || 0) + 1; }; });
  const panel = await openRecipe(page, mlynci);
  expect(await paper(page)).toContain('Порції: 6');

  await more(panel).click();
  await more(panel).click();
  await expect(stepper(panel).getByRole('status')).toHaveText('8 порцій');
  await panel.getByRole('button', { name: 'Надрукувати' }).click();
  expect(await page.evaluate(() => window.printed)).toBe(1);
  // A guest has no steps, so nothing is said about them.
  await expect(panel.getByText(stepsNote)).toHaveCount(0);
  const text = await paper(page);
  for (const shown of ['Порції: 8', '1 год 30 хв', '≈266,67 г']) expect(text).toContain(shown);
  for (const hidden of [note, 'Як у рецепті', '8 порцій']) expect(text).not.toContain(hidden);
  expect(new URL(page.url()).search).toBe(`?recipe=${mlynci.id}`);
  await expect(panel.locator('[data-share]')).toHaveAttribute('data-url', new RegExp(`/\\?recipe=${mlynci.id}$`));
});

test('the steps say their amounts are not recalculated, on screen and on paper', async ({ page }) => {
  await register(page);
  const panel = await openRecipe(page, mlynci);
  await expect(panel.locator('.ui-steps li').first()).toBeVisible();
  await expect(panel.getByText(stepsNote)).toHaveCount(0);
  expect(await paper(page)).not.toContain(stepsNote);

  await more(panel).click();
  await expect(panel.getByText(stepsNote)).toBeVisible();
  expect(await paper(page)).toContain(stepsNote);

  await back(panel).click();
  await expect(panel.getByText(stepsNote)).toHaveCount(0);
});

test('closing the panel and opening another recipe reset the servings', async ({ page }) => {
  let panel = await openRecipe(page, mlynci);
  await more(panel).click();
  await expect(back(panel)).toBeVisible();
  await panel.getByRole('button', { name: 'Закрити' }).click();
  await expect(panel).toBeHidden();

  await page.getByTestId('recipe-card').getByRole('button', { name: mlynci.name, exact: true }).first().click();
  await expect(stepper(panel).getByRole('status')).toHaveText('6 порцій');
  await more(panel).click();
  await page.keyboard.press('Escape');

  const salad = sample('greek-salad');
  await page.getByTestId('recipe-card').getByRole('button', { name: salad.name, exact: true }).first().click();
  panel = page.getByRole('dialog', { name: salad.name });
  await expect(stepper(panel).getByRole('status')).toHaveText('4 порції');
  await expect(panel.getByRole('button', { name: /Як у рецепті/ })).toHaveCount(0);
  // A counted unit takes the form of the new number.
  await expect(amount(panel, 'Часник')).toHaveText('1 зубчик');
  for (let i = 0; i < 4; i++) await more(panel).click();
  await expect(amount(panel, 'Часник')).toHaveText('2 зубчики');
});

test('a recipe without known servings is shown as written', async ({ page }) => {
  const panel = await openRecipe(page, borscht);
  await expect(stepper(panel)).toHaveCount(0);
  await expect(panel.getByText(/\d+ (хв|год)$/)).toHaveCount(0);
  await expect(amount(panel, 'Часник')).toHaveText('2 зубчики');
  expect(await paper(page)).not.toContain('Порції');
});

test('the shopping list keeps the recipe as written', async ({ page }) => {
  await register(page);
  const panel = await openRecipe(page, mlynci);
  await more(panel).click();
  await panel.getByRole('button', { name: 'Додати в план' }).click();
  await panel.getByRole('button', { name: 'Закрити' }).click();
  await page.getByTestId('plan-bar').getByRole('button', { name: 'Відкрити список' }).click();
  await expect(page.getByTestId('shopping-list')).toContainText('200 г');
});

test('nothing scrolls sideways at 320px', async ({ page }, info) => {
  await page.setViewportSize({ width: 320, height: 700 });
  const panel = await openRecipe(page, mlynci);
  await more(panel).click();
  await expect(back(panel)).toBeVisible();
  const overflow = await panel.evaluate((root) =>
    [document.documentElement, root.querySelector('.ui-panel-scroll')].map((el) => el.scrollWidth - el.clientWidth));
  expect(Math.max(...overflow)).toBeLessThanOrEqual(0);
  await stepper(panel).scrollIntoViewIfNeeded();
  await page.screenshot({ path: info.outputPath('servings-320.png') });
});

test('servings at 768px', async ({ page }, info) => {
  await page.setViewportSize({ width: 768, height: 900 });
  const panel = await openRecipe(page, mlynci);
  await more(panel).click();
  await expect(back(panel)).toBeVisible();
  await page.screenshot({ path: info.outputPath('servings-768.png') });
});
