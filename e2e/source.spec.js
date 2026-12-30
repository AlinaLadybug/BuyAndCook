const { test, expect } = require('@playwright/test');
const { recipes } = require('../src/BuyAndCook.Mobile/wwwroot/data/recipes.json');

const plov = recipes.find((recipe) => recipe.id === 'plov-pork');

test('the source link names Cookpad and opens in a new tab', async ({ page }) => {
  await page.goto(`/?recipe=${plov.id}`);
  const link = page.getByRole('dialog', { name: plov.name }).locator(`a[href="${plov.sourceUrl}"]`);
  await expect(link).toHaveText('Рецепт на Cookpad');
  await expect(link).toHaveAccessibleName('Рецепт на Cookpad, відкриється в новій вкладці');
  await expect(link).toHaveAttribute('target', '_blank');
  await expect(link).toHaveAttribute('rel', 'noopener');
});
