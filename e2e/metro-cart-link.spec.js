const { test, expect } = require('@playwright/test');
const { register } = require('./account');

test.skip(process.env.METRO_E2E !== 'true', 'Metro is hidden for now; set METRO_E2E=true to run');

test('creates a live Metro cart and prepares a Metro restore handoff', async ({ page }) => {
  test.setTimeout(180000);

  await register(page);

  const cards = page.getByTestId('recipe-card');
  await expect(cards.first()).toBeVisible();
  const recipeCount = Math.min(await cards.count(), 2);
  for (let index = 0; index < recipeCount; index += 1) {
    await cards.nth(index).getByRole('button', { name: /^Додати: / }).click();
  }

  await expect(page.getByRole('button', { name: /^У плані: / }).first()).toBeVisible();

  await page.getByTestId('plan-bar').getByRole('button', { name: 'Відкрити список' }).click();
  await expect(page.getByTestId('shopping-list').getByRole('listitem').first()).toBeVisible();

  const metroCard = page.getByTestId('metro-card');
  await expect(metroCard).toBeVisible();

  const buildButton = page.getByRole('button', { name: 'Create Metro cart link' });
  await expect(buildButton).toBeEnabled();
  await buildButton.click();

  await expect(metroCard.getByText(/Added .* to Metro cart\./)).toBeVisible({ timeout: 120000 });
  await expect(metroCard.getByText('Unable to build Metro cart.')).toHaveCount(0);

  const cartLink = metroCard.locator('a').filter({ hasText: '/metro/cart/' });
  await expect(cartLink).toBeVisible();
  const shareUrl = await cartLink.getAttribute('href');
  expect(shareUrl).toContain('/metro/cart/');

  const restoreButton = metroCard.getByTestId('metro-restore-bookmarklet-copy');
  await expect(restoreButton).toBeVisible();

  const bookmarklet = await restoreButton.getAttribute('data-bookmarklet');
  expect(bookmarklet).toBeTruthy();
  expect(bookmarklet).toContain("javascript:(()=>{");
  expect(bookmarklet).toContain("localStorage.setItem('anonymousCartId'");
  expect(bookmarklet).toContain("localStorage.setItem('anonymousCartStore'");
  expect(bookmarklet).toContain("document.cookie='anonymousUserId='");
  expect(bookmarklet).toContain("document.cookie='SES2_customerAdr_='");
  expect(bookmarklet).toContain("MShopCookieCategoriesC");
  expect(bookmarklet).toContain("MShopCookieCategoriesL");

  await page.goto(shareUrl);
  await expect(page.getByRole('heading', { name: 'Metro Cart' })).toBeVisible();
  await expect(page.locator('.silpo-cart-item').first()).toBeVisible({ timeout: 60000 });

  const firstItemText = (await page.locator('.silpo-cart-item span').first().textContent())?.trim();
  expect(firstItemText).toBeTruthy();
});
