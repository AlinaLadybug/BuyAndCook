const { test, expect } = require('@playwright/test');
const { register, signUp } = require('./account');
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

test('guest search by name or ingredient lives in the address', async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 400 });
  await openHome(page);
  const search = page.getByLabel('Страва або продукт');
  const cards = page.getByTestId('recipe-card');
  const query = 'свиняча підчеревина';
  const address = (q) => expect.poll(() => new URL(page.url()).searchParams.get('q')).toBe(q);

  // The first letter hides the hero and may move the page; nothing after it should.
  await search.pressSequentially(query[0]);
  await expect(page.getByTestId('hero')).toHaveCount(0);
  await page.evaluate(() => window.scrollTo(0, 100));
  await search.pressSequentially(query.slice(1));
  await address(query);
  await expect(cards).toHaveCount(1);
  await expect(cards).toContainText(plov.name); // found by ingredient
  await expect(search).toHaveValue(query);
  await expect(search).toBeFocused();
  expect(await page.evaluate(() => window.scrollY)).toBe(100);
  expect(new URL(page.url()).pathname).toBe('/');

  await page.reload();
  await page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
  await expect(search).toHaveValue(query);
  await expect(cards).toHaveCount(1);

  await page.getByRole('button', { name: 'Стерти пошук' }).click();
  await address(null);
  await expect(cards).toHaveCount(recipes.length);

  await search.fill(plov.name);
  await address(plov.name);
  await page.getByRole('link', { name: 'Рецепти', exact: true }).filter({ visible: true }).click();
  await address(null);
  await expect(search).toHaveValue('');
  await expect(cards).toHaveCount(recipes.length);

  await search.fill('ананас');
  const status = page.getByRole('status');
  await expect(status).toContainText('Нічого не знайшли за запитом «ананас»');
  await expect(status).toContainText('Перевір написання або спробуй інший продукт.');
  await expect(page.getByRole('alert')).toHaveCount(0);
  await expect(cards).toHaveCount(0);
});

test('no results inside a category points to all recipes', async ({ page }) => {
  await openHome(page);
  await page.getByRole('button', { name: 'Супи', exact: true }).click();
  await page.getByLabel('Страва або продукт').fill(plov.name);
  const status = page.getByRole('status');
  await expect(status).toContainText('Спробуй категорію «Усі» або інший продукт.');
  await expect(status).not.toContainText('Перевір написання');
});

test('a browser that refuses to change the address keeps the page alive', async ({ page }) => {
  await openHome(page);
  await page.evaluate(() => {
    history.replaceState = () => {
      window.refused = (window.refused || 0) + 1;
      throw new DOMException('Attempt to use history.replaceState() too often', 'SecurityError');
    };
  });
  const search = page.getByLabel('Страва або продукт');
  const cards = page.getByTestId('recipe-card');

  await search.fill(plov.name);
  await expect(cards).toHaveCount(1);
  await expect.poll(() => page.evaluate(() => window.refused)).toBeGreaterThan(0);
  await search.fill('ананас');
  await expect(cards).toHaveCount(0);
  await search.fill(plov.name);
  await expect(cards).toHaveCount(1);
  await expect(page.locator('#blazor-error-ui')).toBeHidden();
});

// Holds what the server sends until release(). Call before the page is opened.
async function holdServer(page) {
  let held = null;
  let socket;
  await page.routeWebSocket(/_blazor/, (ws) => {
    socket = ws;
    const server = ws.connectToServer();
    server.onMessage((message) => (held ? held.push(message) : ws.send(message)));
  });
  return {
    hold: () => (held = []),
    count: () => held.length,
    release: () => {
      held.forEach((message) => socket.send(message));
      held = null;
    }
  };
}

test('a late address write does not bring the old search back', async ({ page }) => {
  // The address write for the query arrives after the navigation.
  const server = await holdServer(page);
  await openHome(page);
  const search = page.getByLabel('Страва або продукт');

  server.hold();
  await search.fill('ананас');
  await page.getByRole('link', { name: 'Рецепти', exact: true }).filter({ visible: true }).click();
  await expect.poll(() => server.count()).toBeGreaterThan(1);
  server.release();

  await expect(search).toHaveValue('');
  await expect(page.getByTestId('recipe-card')).toHaveCount(recipes.length);
  await expect.poll(() => new URL(page.url()).searchParams.get('q')).toBe(null);
});

test('a late address write does not overwrite the address of another page', async ({ page }) => {
  const server = await holdServer(page);
  await openHome(page);

  server.hold();
  await page.getByLabel('Страва або продукт').fill('ананас');
  await page.evaluate(() => Blazor.navigateTo('/counter'));
  await expect.poll(() => server.count()).toBeGreaterThan(1);
  server.release();

  // The write was sent before the page, so it has run by now.
  await expect(page.getByRole('heading', { name: 'Counter' })).toBeVisible();
  expect(new URL(page.url()).pathname + new URL(page.url()).search).toBe('/counter');
});

test('the late close of one recipe does not clear the next one', async ({ page }) => {
  const salad = recipes.find((recipe) => recipe.id !== plov.id);
  const server = await holdServer(page);
  await openHome(page);
  await openRecipe(page);
  await address(page, 'recipe', plov.id);

  // The server handles both addresses before the browser closes the first dialog and reports it.
  server.hold();
  await page.evaluate(() => Blazor.navigateTo('/'));
  await page.evaluate((id) => Blazor.navigateTo(`/?recipe=${id}`), salad.id);
  await page.waitForTimeout(1000);
  server.release();

  // Time for the close event to make its round trip.
  await page.waitForTimeout(1000);
  await expect(page.getByRole('dialog', { name: salad.name })).toBeVisible();
  expect(param(page, 'recipe')).toBe(salad.id);
});

for (const width of [360, 1440]) {
  test(`a long plain dish of the day keeps its label inside the hero at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 800 });
    await openHome(page);
    const hero = page.getByTestId('hero');
    await hero.evaluate((el) => {
      el.classList.add('ui-hero-plain');
      el.querySelector('img')?.remove();
      el.querySelector('h2').textContent = 'Дуже довга назва страви дня '.repeat(8);
    });
    const top = (locator) => locator.evaluate((el) => el.getBoundingClientRect().top);
    expect(await top(hero.getByText('Страва дня', { exact: true }))).toBeGreaterThanOrEqual(await top(hero));
  });
}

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

const param = (page, name) => new URL(page.url()).searchParams.get(name);
const address = (page, name, value) => expect.poll(() => param(page, name)).toBe(value);
const ready = (page) => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });

test('a recipe address opens the panel, survives a reload and is cleared on close', async ({ page }) => {
  await page.goto(`/?recipe=${plov.id}`);
  await ready(page);
  const panel = page.getByRole('dialog', { name: plov.name });
  const expectPanel = async () => {
    await expect(panel).toContainText(`Автор: ${plov.author}`);
    for (const ingredient of plov.ingredients) {
      await expect(panel.getByRole('listitem').filter({ hasText: ingredient.name }).first()).toBeVisible();
    }
  };
  await expectPanel();
  const html = await page.content();
  for (const step of plov.steps) {
    expect(html).not.toContain(step);
  }

  await page.reload();
  await ready(page);
  await expectPanel();

  await panel.getByRole('button', { name: 'Закрити' }).click();
  await expect(panel).toBeHidden();
  await address(page, 'recipe', null);

  await openRecipe(page);
  await address(page, 'recipe', plov.id);
  await page.keyboard.press('Escape');
  await expect(panel).toBeHidden();
  await address(page, 'recipe', null);

  await openRecipe(page);
  await address(page, 'recipe', plov.id);
  await page.mouse.click(5, 5); // the backdrop
  await expect(panel).toBeHidden();
  await address(page, 'recipe', null);
});

test('the search and the recipe share the address', async ({ page }) => {
  await page.goto(`/?q=${encodeURIComponent(plov.name)}&recipe=${plov.id}&utm=x`);
  await ready(page);
  const panel = page.getByRole('dialog', { name: plov.name });
  const search = page.getByLabel('Страва або продукт');
  await expect(panel).toBeVisible();
  await expect(search).toHaveValue(plov.name);

  await page.keyboard.press('Escape');
  await address(page, 'recipe', null);
  expect(param(page, 'q')).toBe(plov.name);
  expect(param(page, 'utm')).toBe('x');

  await search.fill('свиняча');
  await address(page, 'q', 'свиняча');
  await openRecipe(page);
  await address(page, 'recipe', plov.id);
  expect(param(page, 'q')).toBe('свиняча');
  await page.keyboard.press('Escape');
  await address(page, 'recipe', null);
  expect(param(page, 'q')).toBe('свиняча');

  // A real navigation and the way back keep the panel in step with the address.
  await page.getByRole('link', { name: 'Рецепти', exact: true }).filter({ visible: true }).click();
  await address(page, 'q', null);
  await openRecipe(page);
  await address(page, 'recipe', plov.id);
  await page.goBack();
  await expect(panel).toBeHidden();
  await address(page, 'recipe', null);
  await page.goForward();
  await address(page, 'recipe', plov.id);
  await expect(panel).toBeVisible();
});

test('an unknown recipe id shows the catalogue and leaves the address', async ({ page }) => {
  await page.goto('/?recipe=no-such-recipe');
  await ready(page);
  await address(page, 'recipe', null);
  await expect(page.getByRole('dialog')).toHaveCount(0);
  await expect(page.getByTestId('recipe-card')).toHaveCount(recipes.length);
});

test('a signed-in user gets the steps through a recipe address', async ({ page }) => {
  await register(page);
  await page.goto(`/?recipe=${plov.id}`);
  await ready(page);
  const panel = page.getByRole('dialog', { name: plov.name });
  await expect(panel.getByRole('listitem').filter({ hasText: plov.steps[0] })).toBeVisible();
});

test('the cookie of a deleted account gets no steps', async ({ page, request }) => {
  const data = await register(page);
  const { accessToken } = await (await request.post('/api/auth/login', { data })).json();
  const deleted = await request.delete('/api/account', { headers: { Authorization: `Bearer ${accessToken}` } });
  expect(deleted.status()).toBe(204);

  await page.goto(`/?recipe=${plov.id}`);
  await ready(page);
  const panel = page.getByRole('dialog', { name: plov.name });
  await expect(panel).toContainText('Кроки приготування видно після входу.');
  await expect(panel.getByRole('listitem').filter({ hasText: plov.steps[0] })).toHaveCount(0);
  await page.keyboard.press('Escape');
  await expect(page.getByRole('link', { name: 'Увійти' })).toBeVisible();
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
