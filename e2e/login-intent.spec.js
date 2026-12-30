const { test, expect } = require('@playwright/test');
const { register, signUp } = require('./account');
const { recipes } = require('../src/BuyAndCook.Mobile/wwwroot/data/recipes.json');

const plov = recipes.find((recipe) => recipe.id === 'plov-pork');
const other = recipes.find((recipe) => recipe.id !== plov.id);
const recipeAddress = `/?recipe=${plov.id}`;

const ready = (page) => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
const panelOf = (page) => page.getByRole('dialog', { name: plov.name });

async function openHome(page) {
  await page.goto('/');
  await ready(page);
}

async function pressAdd(page, recipe = plov) {
  await page.getByRole('button', { name: `Додати: ${recipe.name}`, exact: true }).click();
  await expect(page).toHaveURL(/\/login\?/);
}

async function expectLoginPage(page, returnUrl) {
  const url = new URL(page.url());
  expect(url.searchParams.get('returnUrl')).toBe(returnUrl);
  expect(url.searchParams.get('add')).toBe(plov.id);
  await expect(page.getByText(`Після входу додамо «${plov.name}» у план.`)).toBeVisible();
}

async function expectReturned(page) {
  await expect(page).toHaveURL((url) => url.pathname + url.search === recipeAddress);
  await ready(page);
  await expect(panelOf(page).getByRole('button', { name: 'Прибрати з плану' })).toBeVisible();
}

async function expectPlan(page, ...names) {
  await openHome(page);
  // The header button also shows the number of dishes.
  await page.getByRole('navigation', { name: 'Розділи' }).getByRole('button', { name: /^Список/ }).click();
  const list = page.getByRole('dialog', { name: 'Список покупок' });
  await expect(list).toBeVisible();
  await expect(list.getByTestId('plan-dishes').getByRole('listitem')).toHaveCount(names.length);
  for (const name of names) {
    await expect(list.getByRole('button', { name: `Прибрати: ${name}`, exact: true })).toBeVisible();
  }
}

async function logIn(page, email, password) {
  const form = page.locator('form[action="/account/login"]');
  await form.getByLabel('Email').fill(email);
  await form.getByLabel('Пароль').fill(password);
  await form.getByRole('button', { name: 'Увійти' }).click();
}

async function logOut(page) {
  await page.getByRole('button', { name: 'Вийти' }).click();
  await expect(page.getByRole('link', { name: 'Увійти' })).toBeVisible();
}

test('the dish a guest added is in the plan once after registration', async ({ page }) => {
  await openHome(page);
  await pressAdd(page);
  await expectLoginPage(page, recipeAddress);

  await signUp(page);
  await expectReturned(page);
  await expectPlan(page, plov.name);

  await page.goto(recipeAddress);
  await expectReturned(page);
  await expectPlan(page, plov.name);
});

test('Back after removing the added dish does not add it again', async ({ page, browserName }) => {
  await openHome(page);
  await pressAdd(page);
  await signUp(page);
  await expectReturned(page);
  await panelOf(page).getByRole('button', { name: 'Прибрати з плану' }).click();
  await expect(panelOf(page).getByRole('button', { name: 'Додати в план' })).toBeVisible();

  await page.reload();
  await ready(page);
  await expect(panelOf(page).getByRole('button', { name: 'Додати в план' })).toBeVisible();

  await page.goBack();
  // Playwright's Firefox adds a history entry on reload after a redirected POST, with or without this app.
  if (browserName === 'firefox' && /\/\?recipe=/.test(page.url())) await page.goBack();
  await expect(page).toHaveURL(/\/login\?/);
  await expectPlan(page);
});

test('a wrong password first, then the right one adds the dish once', async ({ page }) => {
  const account = await register(page);
  await logOut(page);

  await openHome(page);
  await pressAdd(page);
  await logIn(page, account.email, 'Wrong-password-1');
  await expect(page.getByRole('alert')).toContainText('Невірний email або пароль.');
  await expectLoginPage(page, recipeAddress);

  await logIn(page, account.email, account.password);
  await expectReturned(page);
  await expectPlan(page, plov.name);
});

// The heading is on screen and not covered, also after the circuit has drawn the page again.
async function expectSignInHelp(page) {
  // The help has no ready marker: the first render batch of the circuit tells that Blazor has drawn the page.
  const rendered = new Promise((resolve) => page.once('websocket', (socket) => socket.on('framereceived', ({ payload }) => {
    if (payload.includes('JS.RenderBatch')) {
      resolve();
    }
  })));
  await page.getByRole('link', { name: 'Не вдається увійти?' }).click();
  await expect(page).toHaveURL(/\/help#vhid$/);
  await rendered;
  const title = page.getByRole('heading', { level: 2, name: 'Не вдається увійти' });
  await expect(title).toBeInViewport({ ratio: 1 });
  // Late scripts must not jump back to the top.
  await page.waitForTimeout(500);
  await expect(title).toBeInViewport({ ratio: 1 });
  expect(await title.evaluate((element) => {
    const box = element.getBoundingClientRect();
    return element.contains(document.elementFromPoint(box.x + 1, box.y + box.height / 2));
  })).toBe(true);
}

test('the sign-in help after a wrong password keeps the dish of the guest', async ({ page }) => {
  const account = await register(page);
  await logOut(page);

  for (const [width, height] of [[360, 640], [768, 800], [1440, 800]]) {
    await page.setViewportSize({ width, height });
    await openHome(page);
    await pressAdd(page);
    await logIn(page, account.email, 'Wrong-password-1');
    await expect(page.getByRole('alert')).toContainText('Невірний email або пароль.');
    await test.info().attach(`login-${width}`, { body: await page.screenshot({ fullPage: true }), contentType: 'image/png' });

    await expectSignInHelp(page);
    await test.info().attach(`help-${width}`, { body: await page.screenshot(), contentType: 'image/png' });

    await page.goBack();
    await expect(page).toHaveURL(/\/login\?/);
    await expectLoginPage(page, recipeAddress);
  }

  await logIn(page, account.email, account.password);
  await expectReturned(page);
  await expectPlan(page, plov.name);
});

test('browsing without sign-in returns to the recipe with nothing added', async ({ page }) => {
  await openHome(page);
  await pressAdd(page);
  await page.getByRole('link', { name: 'Переглянути рецепти без входу' }).click();

  await expect(page).toHaveURL((url) => url.pathname + url.search === recipeAddress);
  await ready(page);
  const panel = panelOf(page);
  await expect(panel.getByRole('button', { name: 'Додати в план' })).toBeVisible();
  await expect(panel.getByRole('link', { name: 'Увійти' }))
    .toHaveAttribute('href', `/login?returnUrl=${encodeURIComponent(recipeAddress)}`);
  await expect(page.getByTestId('plan-bar')).toHaveCount(0);
});

test('a Cyrillic search stays in the return address', async ({ page }) => {
  const query = 'свиняча';
  const back = `${recipeAddress}&q=${encodeURIComponent(query)}`;
  await openHome(page);
  await page.getByLabel('Страва або продукт').fill(query);
  await expect(page.locator('.ui-header').getByRole('link', { name: 'Увійти' }))
    .toHaveAttribute('href', `/login?returnUrl=${encodeURIComponent(`/?q=${encodeURIComponent(query)}`)}`);

  await pressAdd(page);
  await expectLoginPage(page, back);

  await signUp(page);
  await expect(page).toHaveURL((url) => url.searchParams.get('recipe') === plov.id && url.searchParams.get('q') === query);
  await ready(page);
  await expect(panelOf(page).getByRole('button', { name: 'Прибрати з плану' })).toBeVisible();
  await expect(page.getByLabel('Страва або продукт')).toHaveValue(query);
});

test('the other dishes of the plan are kept when the action completes', async ({ page }) => {
  const account = await register(page);
  await openHome(page);
  await page.getByRole('button', { name: `Додати: ${other.name}`, exact: true }).click();
  await expect(page.getByTestId('plan-bar')).toBeVisible();
  await logOut(page);

  await openHome(page);
  await pressAdd(page);
  await logIn(page, account.email, account.password);
  await expectReturned(page);
  await expectPlan(page, plov.name, other.name);
});
