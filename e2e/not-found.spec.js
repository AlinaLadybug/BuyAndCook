const { test, expect } = require('@playwright/test');

const ready = (page) => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
const heading = (page) => page.getByRole('heading', { level: 1, name: 'Такої сторінки немає' });

// The search lands on the home page with the typed words and their result.
async function searchPlov(page) {
  await expect(heading(page)).toBeVisible();
  await page.getByLabel('Страва або продукт').fill('плов');
  await page.getByRole('button', { name: 'Шукати' }).click();
  await expect(page).toHaveURL((url) => url.pathname === '/' && url.searchParams.get('q') === 'плов');
  await ready(page);
  await expect(page.getByLabel('Страва або продукт')).toHaveValue('плов');
  await expect(page.getByTestId('recipe-card').first()).toContainText(/плов/i);
}

test('an unknown address leads to the search', async ({ page }) => {
  const response = await page.goto('/no/such/page');
  expect(response.status()).toBe(404);
  await searchPlov(page);
});

test('an unknown address reached inside the app leads to the search', async ({ page }) => {
  await page.goto('/');
  await ready(page);
  await page.evaluate(() => Blazor.navigateTo('/no-such-page'));
  await searchPlov(page);

  await page.evaluate(() => Blazor.navigateTo('/no-such-page'));
  await page.getByRole('link', { name: 'До рецептів' }).click();
  await expect(page).toHaveURL((url) => url.pathname === '/' && !url.search);
  await expect(page.getByTestId('recipe-card').first()).toBeVisible();
});

test('the unknown address page leads home and follows the UI rules', async ({ page }) => {
  await page.goto('/no-such-page');
  for (const width of [360, 768, 1440]) {
    await page.setViewportSize({ width, height: 800 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0);
    const small = await page.locator('.ui').locator('a, button, input').filter({ visible: true }).evaluateAll((elements) => elements
      .filter((el) => el.getBoundingClientRect().height < 43.9 || el.getBoundingClientRect().width < 43.9)
      .map((el) => el.outerHTML));
    expect(small).toEqual([]);
  }

  await page.getByRole('link', { name: 'BuyAndCook' }).click();
  await expect(page).toHaveURL((url) => url.pathname === '/');
  await expect(page.getByTestId('recipe-card').first()).toBeVisible();

  await page.goto('/no-such-page');
  await page.getByRole('button', { name: 'Шукати' }).click();
  await ready(page);
  await expect(page.getByLabel('Страва або продукт')).toHaveValue('');
});
