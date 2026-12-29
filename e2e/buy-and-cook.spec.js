const { test, expect } = require('@playwright/test');
const { register } = require('./account');

test('builds a meal plan and generates a shopping list', async ({ page }) => {
  await register(page);

  await expect(page.getByRole('heading', { name: 'Recipes' })).toBeVisible();
  const cards = page.locator('.card');
  await expect(cards.first()).toBeVisible();

  const addButtons = page.getByRole('button', { name: 'Add to plan' });
  if (await addButtons.count() > 0) {
    await addButtons.first().click();
  }
  await expect(page.getByRole('button', { name: 'Remove' }).first()).toBeVisible();
  await expect(page.locator('.plan li').first()).toBeVisible();

  const generateButton = page.getByRole('button', { name: 'Generate' });
  await expect(generateButton).toBeEnabled();
  await generateButton.click();

  const shoppingItems = page.locator('.shopping li');
  await expect(shoppingItems.first()).toBeVisible();

  await expect(page.getByText('Metro')).toHaveCount(1); // only the theme name
});
