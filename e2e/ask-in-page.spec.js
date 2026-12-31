const { test, expect } = require('@playwright/test');
const os = require('os');
const path = require('path');
const { DatabaseSync } = require('node:sqlite');
const { register, activate } = require('./account');

// The server's own database, as playwright.config.js names it.
const database = process.env.BUYANDCOOK_DB_PATH || path.join(os.tmpdir(), 'buyandcook-e2e', 'buyandcook-e2e.db');
const sql = (action) => {
  const db = new DatabaseSync(database);
  try {
    return action(db);
  } finally {
    db.close();
  }
};
const count = (name) => sql((db) => db.prepare('SELECT COUNT(*) AS n FROM OwnRecipes WHERE Name = ?').get(name).n);

const nameField = (page) => page.getByRole('textbox', { name: 'Назва рецепта', exact: true });
const question = (page) => page.getByRole('alertdialog');
const answer = (page, name) => question(page).getByRole('button', { name, exact: true });
const recipesLink = (page) => page.getByRole('link', { name: 'Рецепти', exact: true }).filter({ visible: true });
const remove = (page) => page.getByRole('button', { name: 'Видалити рецепт' });
const ready = (page) => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
const at = (page, pathname) => expect(page).toHaveURL((url) => url.pathname === pathname);
// Not page.goBack(): the address is put back while the question waits.
const back = (page) => page.evaluate(() => history.back());

// The connection to the server, which can be dropped; the browser connects again by itself.
async function connection(page) {
  const state = { sockets: 0, socket: null };
  await page.routeWebSocket(/_blazor/, (ws) => {
    state.sockets++;
    state.socket = ws;
    const server = ws.connectToServer();
    ws.onMessage((message) => server.send(message));
    server.onMessage((message) => ws.send(message));
  });
  return async () => {
    const before = state.sockets;
    await state.socket.close();
    await expect.poll(() => state.sockets).toBeGreaterThan(before);
    await expect(page.locator('#components-reconnect-modal')).toBeHidden();
  };
}

async function start(page) {
  page.setDefaultTimeout(10000);
  await register(page);
}

// Reached inside the app from "/" through "/saved", so that Back is the app's to handle.
async function typedForm(page, text = 'Набране') {
  await page.goto('/');
  await ready(page);
  for (const address of ['/saved', '/recipes/new']) {
    await page.evaluate((to) => Blazor.navigateTo(to), address);
    await at(page, address);
  }
  await expect(nameField(page)).toBeEnabled();
  await nameField(page).fill(text);
  await expect.poll(() => page.evaluate(() => Object.values(sessionStorage).join())).toContain('SubmissionId');
}

async function ownRecipe(page, name, lines = 'Крупа - 1 кг') {
  await page.goto('/recipes/new');
  await expect(nameField(page)).toBeEnabled();
  await nameField(page).fill(name);
  await page.getByRole('textbox', { name: /^Вставити списком/ }).fill(lines);
  await activate(page.getByRole('button', { name: 'Додати з тексту' }));
  await activate(page.getByRole('button', { name: 'Зберегти рецепт' }));
  await expect(page.getByRole('dialog', { name })).toBeVisible();
}

// Whole inside the screen, with no sideways scrolling.
async function fits(page) {
  expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0);
  // Less than a pixel may be lost to rounding.
  await expect(question(page)).toBeInViewport({ ratio: 0.99 });
  expect(await question(page).evaluate((el) => el.scrollWidth - el.clientWidth)).toBeLessThanOrEqual(0);
}

test('the answer about leaving works after the connection was dropped', async ({ page }) => {
  const drop = await connection(page);
  await start(page);
  await typedForm(page);

  await activate(recipesLink(page));
  await expect(question(page)).toBeVisible();
  await drop();
  await activate(answer(page, 'Залишитися'));
  await expect(question(page)).toHaveCount(0);
  await at(page, '/recipes/new');
  await expect(nameField(page)).toHaveValue('Набране');

  // Back waits in the browser too.
  await back(page);
  await expect(question(page)).toBeVisible();
  await drop();
  await activate(answer(page, 'Покинути'));
  await at(page, '/saved');
});

test('the answer about deleting works after the connection was dropped', async ({ page }) => {
  const drop = await connection(page);
  await start(page);
  const name = `Зникне ${Date.now()}`;
  await ownRecipe(page, name);

  await activate(remove(page));
  await expect(question(page)).toBeFocused();
  await drop();
  await activate(answer(page, 'Залишити'));
  await expect(question(page)).toHaveCount(0);
  expect(count(name)).toBe(1);

  await activate(remove(page));
  await expect(question(page)).toBeVisible();
  await drop();
  await activate(answer(page, 'Видалити'));
  await expect(page.getByRole('status').filter({ hasText: 'Рецепт видалено' })).toBeVisible();
  expect(count(name)).toBe(0);
});

test('Back then stay changes nothing, Back then leave goes to the previous page', async ({ page }) => {
  await start(page);
  await typedForm(page);
  const history = () => page.evaluate(() => window.history.length);
  const length = await history();

  await back(page);
  await expect(question(page)).toContainText('Набраний рецепт не збережеться.');
  await activate(answer(page, 'Залишитися'));
  await expect(question(page)).toHaveCount(0);
  await at(page, '/recipes/new');
  await expect(nameField(page)).toHaveValue('Набране');
  expect(await history()).toBe(length);

  await back(page);
  await activate(answer(page, 'Покинути'));
  await at(page, '/saved');
  expect(await history()).toBe(length);
  await page.goForward();
  await at(page, '/recipes/new');
  // Left for good: nothing is brought back, and nothing is asked on the way out.
  await expect(nameField(page)).toBeEnabled();
  await expect(nameField(page)).toHaveValue('');
  await page.goBack();
  await at(page, '/saved');
  await page.goBack();
  await at(page, '/');
  await expect(question(page)).toHaveCount(0);
});

test('Back pressed again while asked leaves one question, which still works', async ({ page }) => {
  await start(page);
  await typedForm(page);

  const twice = async () => {
    await back(page);
    await expect(question(page)).toBeVisible();
    await back(page);
    // Long enough for the second one to have taken the question over.
    await page.waitForTimeout(1000);
    await expect(question(page)).toBeVisible();
    await at(page, '/recipes/new');
  };
  await twice();
  await activate(answer(page, 'Залишитися'));
  await expect(question(page)).toHaveCount(0);
  await at(page, '/recipes/new');
  await expect(nameField(page)).toHaveValue('Набране');

  await twice();
  await activate(answer(page, 'Покинути'));
  await at(page, '/saved');
  await page.goBack();
  await at(page, '/');
});

test('Escape means stay, and staying gives the focus back', async ({ page }) => {
  await start(page);
  await typedForm(page);
  await nameField(page).focus();

  // Twice with nothing between: Chrome treats a second Escape in a row differently.
  for (let attempt = 0; attempt < 2; attempt++) {
    await back(page);
    await expect(question(page)).toBeFocused();
    await page.keyboard.press('Escape');
    await expect(question(page)).toHaveCount(0);
    await expect(nameField(page)).toBeFocused();
    await at(page, '/recipes/new');
  }

  // Enter on the question itself answers nothing.
  await recipesLink(page).press('Enter');
  await expect(question(page)).toBeFocused();
  await page.keyboard.press('Enter');
  await page.waitForTimeout(500);
  await expect(question(page)).toBeVisible();
  await answer(page, 'Залишитися').press('Enter');
  await expect(question(page)).toHaveCount(0);
  await expect(recipesLink(page)).toBeFocused();
});

test('a save that ends while the question is open is not lost and leaves no question', async ({ page }) => {
  // The browser's answer to the save's first call is kept back: the save is then under way for as long as wanted.
  let armed = false;
  let release;
  await page.routeWebSocket(/_blazor/, (ws) => {
    const server = ws.connectToServer();
    ws.onMessage((message) => {
      if (!armed || !message.includes('EndInvokeJSFromDotNet')) return server.send(message);
      armed = false;
      release = () => server.send(message);
    });
    server.onMessage((message) => ws.send(message));
  });
  await start(page);
  const name = `Встиг ${Date.now()}`;
  await typedForm(page, name);
  armed = true;
  await activate(page.getByRole('button', { name: 'Зберегти рецепт' }));
  await expect.poll(() => Boolean(release)).toBe(true);
  await back(page);
  await expect(question(page)).toBeVisible();
  expect(count(name)).toBe(0);
  release();

  await expect(page.getByRole('dialog', { name })).toBeVisible();
  await expect(question(page)).toHaveCount(0);
  await at(page, '/');
  expect(count(name)).toBe(1);
});

test('the delete question: focus, double presses, Escape', async ({ page }) => {
  await start(page);
  const name = `Двічі ${Date.now()}`;
  await ownRecipe(page, name);
  const panel = page.getByRole('dialog', { name });

  await remove(page).dblclick();
  await expect(question(page)).toBeFocused();
  await expect(remove(page)).toHaveAttribute('aria-disabled', 'true');
  await page.waitForTimeout(500);
  await expect(question(page)).toBeVisible();
  expect(count(name)).toBe(1);

  await answer(page, 'Залишити').dblclick();
  await expect(question(page)).toHaveCount(0);
  await expect(remove(page)).toBeFocused();
  await expect(remove(page)).not.toHaveAttribute('aria-disabled');

  await activate(remove(page));
  await expect(question(page)).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(panel).toBeHidden();
  expect(count(name)).toBe(1);
  // A reopened panel asks nothing.
  await page.getByTestId('recipe-card').filter({ hasText: name }).getByRole('button').first().click();
  await expect(remove(page)).toBeVisible();
  await expect(question(page)).toHaveCount(0);

  await activate(remove(page));
  await answer(page, 'Видалити').dblclick();
  await expect(page.getByRole('status').filter({ hasText: 'Рецепт видалено' })).toBeVisible();
  await expect(page.getByRole('heading', { level: 1 })).toBeFocused();
  expect(count(name)).toBe(0);
});

for (const width of [320, 360, 768, 1440]) {
  test(`both questions fit at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 640 });
    await start(page);
    await ownRecipe(page, 'Дуже довга назва рецепта Найсмачнішийвсвітіборщзпампушками',
      Array.from({ length: 30 }, (_, i) => `Продукт ${i} - 1 кг`).join('\n'));
    await remove(page).scrollIntoViewIfNeeded();
    await activate(remove(page));
    await expect(question(page)).toBeFocused();
    await fits(page);
    await page.screenshot({ path: test.info().outputPath(`delete-${width}.png`) });

    await typedForm(page);
    await activate(recipesLink(page));
    await expect(question(page)).toBeVisible();
    await fits(page);
    await page.screenshot({ path: test.info().outputPath(`leave-${width}.png`) });
  });
}
