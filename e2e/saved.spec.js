const { test, expect } = require('@playwright/test');
const { signUp } = require('./account');
const { recipes } = require('../src/BuyAndCook.Mobile/wwwroot/data/recipes.json');

const [first, second] = recipes;
const password = 'Test-password-1';

const ready = (page) => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });

// DESIGN.md: no sideways scrolling, targets from 44px.
async function expectUiRules(page) {
  for (const width of [360, 768, 1440]) {
    await page.setViewportSize({ width, height: 800 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0);

    const targets = page.locator('.ui').locator('button, a.ui-btn, a.ui-link, a.ui-navlink, .ui-tabbar a').filter({ visible: true });
    expect(await targets.count()).toBeGreaterThan(0);
    const small = await targets.evaluateAll((elements) => elements
      .filter((el) => el.getBoundingClientRect().height < 43.9 || el.getBoundingClientRect().width < 43.9)
      .map((el) => `${el.textContent.trim()}: ${el.getBoundingClientRect().height}`));
    expect(small).toEqual([]);
  }
}

const saveButton = (page, recipe) => page.getByTestId('recipe-card').getByRole('button', { name: `Зберегти: ${recipe.name}`, exact: true });
const savedButton = (page, recipe) => page.getByTestId('recipe-card').getByRole('button', { name: `Збережено: ${recipe.name}`, exact: true });
const openPanel = async (page, recipe) => {
  await page.getByTestId('recipe-card').getByRole('button', { name: recipe.name, exact: true }).click();
  const panel = page.getByRole('dialog', { name: recipe.name });
  await expect(panel).toBeVisible();
  return panel;
};
const savedLink = (page) => page.getByRole('link', { name: 'Збережені', exact: true }).filter({ visible: true });
const tabTops = (page) => page.locator('.ui-tabbar > *').evaluateAll((items) => items.map((el) => el.getBoundingClientRect().top));

// Starts in the open panel of the saved "second", and leaves it the only saved recipe.
async function saveFromTheCatalogue(page) {
  const rows = page.getByRole('main').getByRole('listitem');

  await page.getByRole('dialog').getByRole('button', { name: `Збережено: ${second.name}` }).click();
  await expect(page.getByRole('dialog').getByRole('button', { name: `Зберегти: ${second.name}` })).toBeVisible();
  await page.keyboard.press('Escape');

  await expect(saveButton(page, first)).toHaveAttribute('aria-pressed', 'false');
  await expect(page.locator('button button')).toHaveCount(0);
  await saveButton(page, first).click();
  await expect(savedButton(page, first)).toHaveAttribute('aria-pressed', 'true');
  await expect(savedButton(page, first).locator('svg')).not.toHaveCSS('fill', 'none');

  let panel = await openPanel(page, second);
  const inPanel = panel.getByRole('button', { name: `Зберегти: ${second.name}`, exact: true });
  await expect(inPanel).toHaveText('Зберегти');
  await inPanel.click();
  const pressed = panel.getByRole('button', { name: `Збережено: ${second.name}`, exact: true });
  await expect(pressed).toHaveText('Збережено');
  await expect(pressed).toHaveAttribute('aria-pressed', 'true');

  await page.reload();
  await ready(page);
  panel = page.getByRole('dialog', { name: second.name });
  await expect(panel.getByRole('button', { name: `Збережено: ${second.name}` })).toHaveText('Збережено');
  await page.keyboard.press('Escape');
  await expect(savedButton(page, first)).toBeVisible();
  await expect(savedButton(page, second)).toBeVisible();

  await expectUiRules(page);
  await page.setViewportSize({ width: 360, height: 800 });
  await expect(page.locator('.ui-tabbar > *')).toHaveText(['Рецепти', 'Календар', 'Список', 'Збережені']);
  expect(new Set(await tabTops(page)).size).toBe(1);

  await savedLink(page).click();
  await expect(page).toHaveURL((url) => url.pathname === '/saved');
  await ready(page);
  await expect(rows).toHaveCount(2);
  await expect(page.locator('.ui-tabbar > *')).toHaveText(['Рецепти', 'Календар', 'Список', 'Збережені']);
  await expectUiRules(page);

  // "Список" opens the list of the catalogue, and the address forgets it.
  await page.getByRole('link', { name: 'Список', exact: true }).filter({ visible: true }).click();
  await expect(page.getByRole('dialog', { name: 'Список покупок' })).toBeVisible();
  await expect(page).toHaveURL((url) => url.pathname === '/' && url.search === '');
  await page.keyboard.press('Escape');

  // Keyboard: the focus stays on the button.
  await savedButton(page, first).focus();
  await page.keyboard.press('Enter');
  await expect(saveButton(page, first)).toHaveAttribute('aria-pressed', 'false');
  await expect(saveButton(page, first)).toBeFocused();
  await page.keyboard.press('Space');
  await expect(savedButton(page, first)).toBeFocused();
  await page.keyboard.press('Space');
  await expect(saveButton(page, first)).toBeFocused();

  await savedLink(page).click();
  await ready(page);
  await expect(rows).toHaveCount(1);
  await expect(rows).toContainText(second.name);

  await rows.getByRole('link', { name: second.name }).click();
  panel = page.getByRole('dialog', { name: second.name });
  await panel.getByRole('button', { name: `Збережено: ${second.name}` }).click();
  await expect(panel.getByRole('button', { name: `Зберегти: ${second.name}` })).toHaveText('Зберегти');
  await page.keyboard.press('Escape');
  await savedLink(page).click();
  await expect(page.getByText('Тут поки порожньо.')).toBeVisible();

  await page.goto('/');
  await ready(page);
  await saveButton(page, second).click();
  await expect(savedButton(page, second)).toBeVisible();
}

// One account for the whole story: sign-in attempts are limited per minute.
test('a guest signs in and manages the saved recipes', async ({ page, request }) => {
  await page.goto('/saved');
  await expect(page).toHaveURL(/\/login\?ReturnUrl=%2Fsaved$/);
  await expect(page.locator('form[action="/account/register"] input[name="returnUrl"]')).toHaveValue('/saved');

  // Registers as a guest who saves from a card.
  await page.goto('/');
  await ready(page);
  await saveButton(page, first).click();
  await expect(page.getByText(`Після входу збережемо «${first.name}».`)).toBeVisible();
  const { email } = await signUp(page);
  await expect(page).toHaveURL((url) => url.pathname + url.search === `/?recipe=${first.id}`);
  await expect(page.getByRole('dialog', { name: first.name })
    .getByRole('button', { name: `Збережено: ${first.name}`, exact: true })).toHaveAttribute('aria-pressed', 'true');

  await page.goto('/saved');
  await ready(page);
  await expect(page.getByRole('main').getByRole('listitem')).toHaveText([new RegExp(first.name)]);

  const login = await request.post('/api/auth/login', { data: { email, password } });
  const headers = { Authorization: `Bearer ${(await login.json()).accessToken}` };
  expect((await request.delete(`/api/saved/${first.id}`, { headers })).status()).toBe(204);
  await page.reload();
  await ready(page);
  await expect(page.getByRole('heading', { name: 'Збережені рецепти' })).toBeVisible();
  await expect(page.getByText('Тут поки порожньо.')).toBeVisible();
  await expect(page.getByRole('link', { name: 'Знайти рецепт' })).toHaveAttribute('href', '/');
  await expectUiRules(page);

  for (const recipe of [first, second]) {
    expect((await request.put(`/api/saved/${recipe.id}`, { headers })).status()).toBe(204);
  }
  await page.reload();
  await ready(page);
  const rows = page.getByRole('main').getByRole('listitem');
  await expect(rows).toHaveCount(2);
  const row = rows.filter({ hasText: first.name });
  await expect(row.getByRole('link', { name: first.name })).toHaveAttribute('href', `/?recipe=${first.id}`);
  await expectUiRules(page);

  const saved = async () => (await (await request.get('/api/saved', { headers })).json()).recipeIds;
  // Keyboard only: the focus stays on the button, so Enter again undoes.
  await row.getByRole('button', { name: `Прибрати: ${first.name}` }).focus();
  await page.keyboard.press('Enter');
  await expect(row).toContainText('Прибрано');
  await expect(rows).toHaveCount(2);
  await expect.poll(saved).toEqual([second.id]);
  await expect(row.getByRole('button', { name: `Повернути: ${first.name}` })).toBeFocused();
  await expectUiRules(page);

  await page.keyboard.press('Enter');
  await expect(row).not.toContainText('Прибрано');
  await expect.poll(async () => (await saved()).sort()).toEqual([first.id, second.id].sort());

  // A removed row is gone only after the page is left.
  await row.getByRole('button', { name: `Прибрати: ${first.name}` }).click();
  await expect(row).toContainText('Прибрано');
  await page.reload();
  await ready(page);
  await expect(rows).toHaveCount(1);

  await rows.getByRole('link', { name: second.name }).click();
  await expect(page.getByRole('dialog', { name: second.name })).toBeVisible();

  await saveFromTheCatalogue(page);

  // A save that the database refuses: the account is gone while the page is still open.
  await page.goto('/saved');
  await ready(page);
  await rows.getByRole('button', { name: `Прибрати: ${second.name}` }).click();
  await expect(rows).toContainText('Прибрано');
  const catalogue = await page.context().newPage();
  await catalogue.goto('/');
  await ready(catalogue);
  expect((await request.delete('/api/account', { headers })).status()).toBe(204);
  await rows.getByRole('button', { name: `Повернути: ${second.name}` }).click();
  await expect(page.getByRole('alert')).toHaveText('Не вдалося повернути рецепт.');
  await expect(rows).toContainText('Прибрано');

  await saveButton(catalogue, first).click();
  await expect(catalogue.getByRole('alert')).toHaveText('Не вдалося зберегти рецепт.');
  await expect(saveButton(catalogue, first)).toHaveAttribute('aria-pressed', 'false');
});

test('a guest who saves is sent to sign in with the recipe to save', async ({ page }) => {
  const expectLogin = async () => {
    await expect(page).toHaveURL(/\/login\?/);
    const params = new URL(page.url()).searchParams;
    expect(params.get('returnUrl')).toBe(`/?recipe=${first.id}`);
    expect(params.get('save')).toBe(first.id);
    expect(params.has('add')).toBe(false);
  };

  await page.goto('/');
  await ready(page);
  await expectUiRules(page);
  await saveButton(page, first).focus();
  await page.keyboard.press('Enter');
  await expectLogin();

  await page.goto('/');
  await ready(page);
  const panel = await openPanel(page, first);
  await panel.getByRole('button', { name: `Зберегти: ${first.name}`, exact: true }).click();
  await expectLogin();

  await page.goto('/');
  await ready(page);
  await savedLink(page).click();
  await expect(page).toHaveURL(/\/login\?ReturnUrl=%2Fsaved$/);
});
