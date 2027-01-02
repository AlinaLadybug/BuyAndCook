const { test, expect } = require('@playwright/test');
const { register } = require('./account');

const ready = (page) => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
const listPanel = (page) => page.getByRole('dialog', { name: 'Список покупок' });
const dishes = (page) => page.getByTestId('plan-dishes').getByRole('listitem');
const products = (page) => page.getByTestId('shopping-list').locator('li:not(.ui-group)');
const chosen = (page) => listPanel(page).locator('details.ui-chosen');

test.use({ viewport: { width: 390, height: 664 } });

async function openList(page) {
  await page.goto('/?list=1');
  await ready(page);
  await expect(listPanel(page)).toBeVisible();
  await expect(page.getByTestId('shopping-list').getByRole('checkbox').first()).toBeEnabled();
  // The panel slides up: nothing is where it stays until then.
  await listPanel(page).evaluate((dialog) => Promise.all(dialog.getAnimations().map((animation) => animation.finished)));
}

// A new account with this many dishes in the plan.
async function withDishes(page, request, count) {
  const account = await register(page);
  const login = await request.post('/api/auth/login', { data: account });
  const headers = { Authorization: `Bearer ${(await login.json()).accessToken}` };
  const recipes = await (await request.get('/api/recipes', { headers })).json();
  for (const recipe of recipes.slice(0, count)) {
    expect((await request.put(`/api/plan/${recipe.id}`, { headers })).ok()).toBe(true);
  }
  await openList(page);
}

// Rows wholly between the top of the panel's scrolled area and the foot.
const rowsInView = (page) => listPanel(page).evaluate((dialog) => {
  const view = dialog.querySelector('.ui-panel-scroll').getBoundingClientRect();
  const foot = dialog.querySelector('.ui-panel-foot').getBoundingClientRect();
  return [...dialog.querySelectorAll('[data-testid="shopping-list"] li:not(.ui-group)')]
    .map((row) => row.getBoundingClientRect())
    .filter((row) => row.top >= view.top && row.bottom <= Math.min(view.bottom, foot.top)).length;
});

const smallTargets = (page) => listPanel(page).locator('button, summary').filter({ visible: true })
  .evaluateAll((elements) => elements
    .filter((el) => el.getBoundingClientRect().height < 43.9 || el.getBoundingClientRect().width < 43.9)
    .map((el) => el.textContent.trim() || el.getAttribute('aria-label')));

test('shows products as soon as the list with two dishes opens', async ({ page, request }) => {
  await withDishes(page, request, 2);
  await expect(chosen(page)).toHaveCount(0);
  await expect(dishes(page)).toHaveCount(2);
  await expect(dishes(page).first()).toBeVisible();
  await page.screenshot({ path: '/tmp/phone-list-2-390.png' });
  expect(await rowsInView(page)).toBeGreaterThanOrEqual(2);
  expect(await smallTargets(page)).toEqual([]);

  // The close button does not lie over the first row.
  const close = await listPanel(page).locator('.ui-close button').boundingBox();
  const remove = await dishes(page).first().getByRole('button').boundingBox();
  expect(close.y + close.height).toBeLessThanOrEqual(remove.y);
});

test('folds six dishes away so that products are in view', async ({ page, request }) => {
  await withDishes(page, request, 6);
  await expect(chosen(page).locator('summary')).toHaveText('6 страв');
  await expect(chosen(page)).not.toHaveAttribute('open');
  await expect(dishes(page).first()).toBeHidden();
  await page.screenshot({ path: '/tmp/phone-list-6-390.png' });
  expect(await rowsInView(page)).toBeGreaterThanOrEqual(2);
  expect(await smallTargets(page)).toEqual([]);

  // Paper gets the products as before, not the dishes.
  await page.emulateMedia({ media: 'print' });
  await expect(chosen(page)).toBeHidden();
  await expect(products(page).first()).toBeVisible();
});

test('stays open while dishes are removed down to three, and folds again at the next opening', async ({ page, request }) => {
  await withDishes(page, request, 5);
  await chosen(page).locator('summary').click();

  for (const left of [4, 3]) {
    await dishes(page).first().getByRole('button', { name: /^Прибрати: / }).click();
    await expect(dishes(page)).toHaveCount(left);
    await expect(chosen(page)).toHaveAttribute('open', '');
    await expect(chosen(page).locator('summary')).toHaveText(left === 4 ? '4 страви' : '3 страви');
    await expect(dishes(page).first()).toBeVisible();
    await expect(listPanel(page).getByRole('heading', { name: 'Список покупок' })).toBeFocused();
  }

  // Three are few enough to show as rows once the panel is opened anew.
  await listPanel(page).locator('.ui-close button').click();
  await page.getByRole('button', { name: 'Список', exact: true }).click();
  await expect(listPanel(page)).toBeVisible();
  await expect(chosen(page)).toHaveCount(0);
  await expect(dishes(page).first()).toBeVisible();
});

test('counts dishes and days together, closed at every opening', async ({ page, request }) => {
  const account = await register(page);
  const login = await request.post('/api/auth/login', { data: account });
  const headers = { Authorization: `Bearer ${(await login.json()).accessToken}` };
  for (const id of ['greek-salad', 'syrnyky']) {
    expect((await request.put(`/api/plan/${id}`, { headers })).ok()).toBe(true);
  }
  for (const date of ['2026-12-30', '2026-12-31']) {
    expect((await request.put(`/api/calendar/${date}/lunch/borscht-ua`, { headers, data: { servings: 2 } })).status()).toBe(204);
    expect((await request.put(`/api/list-days/${date}`, { headers })).status()).toBe(204);
  }

  await openList(page);
  await expect(chosen(page).locator('summary')).toHaveText('2 страви і 2 дні');
  await chosen(page).locator('summary').click();
  await expect(page.getByTestId('list-days').getByRole('listitem').first()).toBeVisible();

  await listPanel(page).locator('.ui-close button').click();
  await page.getByRole('button', { name: 'Список', exact: true }).click();
  await expect(listPanel(page)).toBeVisible();
  await expect(chosen(page)).not.toHaveAttribute('open');
});

test('does not scroll sideways at 320 wide', async ({ page, request }) => {
  await withDishes(page, request, 6);
  await page.setViewportSize({ width: 320, height: 664 });
  await page.screenshot({ path: '/tmp/phone-list-6-320.png' });
  const overflow = () => listPanel(page).locator('.ui-panel-scroll').evaluate((el) => el.scrollWidth - el.clientWidth);
  expect(await overflow()).toBeLessThanOrEqual(0);
  await chosen(page).locator('summary').click();
  await expect(dishes(page).first()).toBeVisible();
  expect(await overflow()).toBeLessThanOrEqual(0);
});
