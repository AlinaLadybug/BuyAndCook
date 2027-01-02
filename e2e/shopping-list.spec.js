const { test, expect } = require('@playwright/test');
const { register, activate } = require('./account');

const card = (page, name) => page.getByTestId('recipe-card').filter({ hasText: name });
const ready = (page) => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
const listPanel = (page) => page.getByRole('dialog', { name: 'Список покупок' });
const products = (page) => page.getByTestId('shopping-list').getByRole('listitem');

// DESIGN.md: no sideways scrolling, targets from 44px.
async function expectUiRules(page) {
  for (const width of [360, 768, 1440]) {
    await page.setViewportSize({ width, height: 800 });
    for (const area of [page.locator('html'), listPanel(page).locator('.ui-panel-scroll')]) {
      expect(await area.evaluate((el) => el.scrollWidth - el.clientWidth)).toBeLessThanOrEqual(0);
    }

    const targets = listPanel(page).locator('button, a, summary').filter({ visible: true });
    expect(await targets.count()).toBeGreaterThan(0);
    const small = await targets.evaluateAll((elements) => elements
      .filter((el) => el.getBoundingClientRect().height < 43.9 || el.getBoundingClientRect().width < 43.9)
      .map((el) => `${el.textContent.trim()}: ${el.getBoundingClientRect().height}`));
    expect(small).toEqual([]);
  }
}

test('shows the dishes a product is for, and opens them', async ({ page }) => {
  await register(page);

  for (const name of ['Борщ', 'Плов', 'Грецький салат']) {
    await card(page, name).getByRole('button', { name: /^Додати: / }).click();
  }
  await page.getByTestId('plan-bar').getByRole('button', { name: 'Відкрити список' }).click();

  // Raisins are only in the pilaf; the carrot is in both the borscht and the pilaf.
  const carrot = products(page).filter({ hasText: 'Морква' });
  await expect(carrot).toContainText('450 г');
  await expect(carrot.getByRole('button')).toHaveText(['Борщ "Наш"', 'Плов']);
  await expect(products(page).filter({ hasText: 'Родзинки' }).getByRole('button')).toHaveText(['Плов']);
  await expect(products(page).filter({ hasText: 'Часник' })).toContainText('7 зубчиків');
  await expectUiRules(page);

  const link = carrot.getByRole('button', { name: 'Плов', exact: true });
  await activate(link);
  const recipe = page.getByRole('dialog', { name: 'Плов' });
  await expect(recipe).toContainText('Інгредієнти');
  await page.keyboard.press('Escape');
  await expect(recipe).toBeHidden();
  await expect(listPanel(page)).toBeVisible();
  await expect(link).toBeFocused();

  // Taken off the plan there, the recipe leaves no product to return to: the focus stays in the list.
  await page.keyboard.press('Enter');
  await recipe.getByRole('button', { name: 'Прибрати з плану' }).press('Enter');
  await expect(recipe.getByRole('button', { name: 'Додати в план' })).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(recipe).toBeHidden();
  await expect(listPanel(page).getByRole('heading', { name: 'Список покупок' })).toBeFocused();

  // So does it when a dish is removed from the list itself.
  await listPanel(page).getByRole('button', { name: /^Прибрати: Борщ/ }).press('Enter');
  await expect(listPanel(page).getByRole('button', { name: /^Прибрати: Борщ/ })).toHaveCount(0);
  await expect(listPanel(page).getByRole('heading', { name: 'Список покупок' })).toBeFocused();
});

test('collapses the dishes of a product used by more than three', async ({ page }) => {
  await register(page);

  for (const name of ['Борщ', 'Плов', 'Сирники', 'Млинці', 'Грецький салат']) {
    await card(page, name).getByRole('button', { name: /^Додати: / }).click();
  }
  await page.getByTestId('plan-bar').getByRole('button', { name: 'Відкрити список' }).click();

  // Salt by the spoon is in four of the five; the syrnyky take a pinch.
  const salt = products(page).filter({ hasText: 'Сіль' }).filter({ has: page.locator('details') });
  await expect(salt.locator('summary')).toHaveText('Для 4 страв');
  await expect(salt.getByRole('button', { name: 'Плов' })).toBeHidden();
  await salt.locator('summary').click();
  await expect(salt.getByRole('button', { name: 'Плов' })).toBeVisible();
  await expectUiRules(page);

  // More than three dishes come folded.
  await listPanel(page).locator('.ui-chosen summary').click();
  await listPanel(page).getByRole('button', { name: 'Прибрати: Сирники' }).click();
  await expect(products(page).filter({ hasText: 'Сирники' })).toHaveCount(0);
  await expect(salt).toContainText('Сіль');
  await expect(salt.locator('details')).toHaveAttribute('open', '');
  await expect(salt.getByRole('button', { name: 'Плов' })).toBeVisible();

  // A real double press: by the second click the next row is under the cursor, and it must stay.
  const dishes = page.getByTestId('plan-dishes').getByRole('listitem');
  await expect(dishes).toHaveCount(4);
  const box = await dishes.first().getByRole('button', { name: /^Прибрати: / }).boundingBox();
  const point = [box.x + box.width / 2, box.y + box.height / 2];
  const underPoint = () => page.evaluate(([x, y]) => document.elementFromPoint(x, y)?.closest('button')?.getAttribute('aria-label') ?? '', point);
  const first = await underPoint();
  await page.mouse.click(...point);
  // Only once the next row has moved up does the second press test anything.
  await expect.poll(async () => {
    const label = await underPoint();
    return label.startsWith('Прибрати: ') && label !== first;
  }).toBe(true);
  // Down and up alone: mouse.click with a clickCount of 2 would press twice more.
  await page.mouse.down({ clickCount: 2 });
  await page.mouse.up({ clickCount: 2 });
  await page.waitForTimeout(500);
  await expect(dishes).toHaveCount(3);
  await page.reload();
  await ready(page);
  await page.getByTestId('plan-bar').getByRole('button', { name: 'Відкрити список' }).click();
  await expect(listPanel(page)).toBeVisible();
  await expect(dishes).toHaveCount(3);
});
