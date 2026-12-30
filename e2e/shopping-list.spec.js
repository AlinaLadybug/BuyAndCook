const { test, expect } = require('@playwright/test');
const { register } = require('./account');

const card = (page, name) => page.getByTestId('recipe-card').filter({ hasText: name });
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

  for (const width of [1440, 360]) {
    await page.setViewportSize({ width, height: 900 });
    await products(page).first().scrollIntoViewIfNeeded();
    await page.screenshot({ path: `/tmp/st0502/list-${width}.png` });
  }

  const link = carrot.getByRole('button', { name: 'Плов', exact: true });
  await link.click();
  const recipe = page.getByRole('dialog', { name: 'Плов' });
  await expect(recipe).toContainText('Інгредієнти');
  await page.keyboard.press('Escape');
  await expect(recipe).toBeHidden();
  await expect(listPanel(page)).toBeVisible();
  await expect(link).toBeFocused();
});
