const { test, expect } = require('@playwright/test');
const { signUp } = require('./account');
const { recipes } = require('../src/BuyAndCook.Mobile/wwwroot/data/recipes.json');

const plov = recipes.find((recipe) => recipe.id === 'plov-pork');

async function openHome(page) {
  await page.goto('/');
  await page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
}

async function openRecipe(page) {
  await page.getByTestId('recipe-card').getByRole('button', { name: plov.name }).first().click();
  const panel = page.getByRole('dialog');
  await expect(panel.getByRole('heading', { name: plov.name })).toBeVisible();
  return panel;
}

test('guest browses and searches recipes', async ({ page }) => {
  await openHome(page);
  await expect(page.getByTestId('recipe-card')).toHaveCount(recipes.length);
  await expect(page.getByRole('link', { name: 'Увійти' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Вийти' })).toHaveCount(0);

  await page.getByLabel('Страва або продукт').fill(plov.name);
  await expect(page.getByTestId('recipe-card')).toHaveCount(1);
  await expect(page.getByTestId('recipe-card')).toContainText(plov.name);
});

test('guest sees a recipe without the cooking steps', async ({ page }) => {
  await openHome(page);
  const panel = await openRecipe(page);

  for (const ingredient of plov.ingredients) {
    await expect(panel.getByRole('listitem').filter({ hasText: ingredient.name }).first()).toBeVisible();
  }
  await expect(panel.getByRole('link', { name: 'Рецепт на Cookpad' })).toHaveAttribute('href', plov.sourceUrl);
  await expect(panel).toContainText('Кроки приготування видно після входу.');
  await expect(panel.getByRole('link', { name: 'Увійти' })).toHaveAttribute('href', '/login?returnUrl=%2F');

  const html = await page.content();
  for (const step of plov.steps) {
    expect(html).not.toContain(step);
  }
});

for (const [name, locate] of [
  ['Додати', (page) => page.getByRole('button', { name: `Додати: ${plov.name}` })],
  ['Список', (page) => page.getByRole('button', { name: 'Список', exact: true })]
]) {
  test(`guest "${name}" leads to sign-in and back`, async ({ page }) => {
    await openHome(page);
    await locate(page).click();
    await expect(page).toHaveURL(/\/login\?returnUrl=%2F$/);

    await signUp(page);
    await expect(page).toHaveURL((url) => url.pathname === '/');
    await expect(page.getByRole('button', { name: 'Вийти' })).toBeVisible();
    await expect(page.getByTestId('plan-bar')).toHaveCount(0);
    await page.getByRole('button', { name: 'Список', exact: true }).click();
    await expect(page.getByRole('dialog')).toContainText('Додай страву');
  });
}

// DESIGN.md: no sideways scrolling, targets from 44px.
async function expectUiRules(page, scope) {
  const overflow = await scope.evaluate((root) =>
    [document.documentElement, ...root.querySelectorAll('.ui-panel-scroll')].map((el) => el.scrollWidth - el.clientWidth));
  expect(Math.max(...overflow)).toBeLessThanOrEqual(0);

  const targets = scope.locator('button, a.ui-btn, a.ui-link, a.ui-navlink, .ui-tabbar a').filter({ visible: true });
  expect(await targets.count()).toBeGreaterThan(0);
  const small = await targets.evaluateAll((elements) => elements
    .filter((el) => el.getBoundingClientRect().height < 43.9)
    .map((el) => `${el.textContent.trim() || el.getAttribute('aria-label')}: ${el.getBoundingClientRect().height}`));
  expect(small).toEqual([]);
}

for (const width of [360, 768, 1440]) {
  test(`guest UI rules at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 800 });
    await openHome(page);
    await expectUiRules(page, page.locator('.ui'));
    if (width === 360) await expect(page.locator('.ui-tabbar')).toBeVisible();

    await expectUiRules(page, await openRecipe(page));
  });
}
