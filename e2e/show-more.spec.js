const { test, expect } = require('@playwright/test');
const { spawn, execFileSync } = require('child_process');
const fs = require('fs');
const net = require('net');
const os = require('os');
const path = require('path');
const { signUp, activate } = require('./account');

// The sample recipes fit on one page, so this spec runs a second server with made-up ones.
const recipes = Array.from({ length: 60 }, (_, i) => ({
  id: `test-${i + 1}`,
  name: i < 30 ? `Тестова страва ${i + 1}` : `Тестовий суп ${i + 1}`,
  ingredients: [{ name: 'Вигаданий продукт', quantity: 1, unit: 'шт' }],
  steps: ['Крок.']
}));
const names = recipes.map((recipe) => recipe.name);

let folder;
let server;
let address;

const freePort = () =>
  new Promise((resolve) => {
    const probe = net.createServer().listen(0, '127.0.0.1', () => {
      const { port } = probe.address();
      probe.close(() => resolve(port));
    });
  });

test.beforeAll(async () => {
  folder = fs.mkdtempSync(path.join(os.tmpdir(), 'buyandcook-more-'));
  const file = path.join(folder, 'recipes.json');
  fs.writeFileSync(file, JSON.stringify({ recipes }));
  address = `http://127.0.0.1:${await freePort()}`;
  // The main server of the run has already built the app. A group of its own, to stop the app with `dotnet run`.
  server = spawn(
    'dotnet',
    ['run', '--no-build', '--project', 'src/BuyAndCook.Web/BuyAndCook.Web.csproj', '--urls', address, '--',
      `Database:Path=${path.join(folder, 'app.db')}`, `Recipes:Path=${file}`, 'SilpoMcp:UseStub=true'],
    { cwd: path.join(__dirname, '..'), stdio: 'ignore', detached: process.platform !== 'win32', env: { ...process.env, ASPNETCORE_ENVIRONMENT: 'Development' } }
  );
  await expect.poll(() => fetch(address).then((r) => r.ok, () => false), { timeout: 50000 }).toBe(true);
});

test.afterAll(() => {
  try {
    if (server?.pid) {
      if (process.platform === 'win32') {
        execFileSync('taskkill', ['/pid', String(server.pid), '/t', '/f']);
      } else {
        process.kill(-server.pid);
      }
    }
  } finally {
    // The kill throws when the server has already exited.
    fs.rmSync(folder, { recursive: true, force: true });
  }
});

async function openHome(page) {
  await page.goto(address);
  await page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
}

const cardNames = (page) => page.locator('.ui-card-name');
const card = (page, index) => page.getByTestId('recipe-card').nth(index).locator('.ui-card-open');
const more = (page) => page.getByRole('button', { name: 'Показати ще' });
const shown = (page) => page.getByRole('status').filter({ hasText: 'Показано' });
const scrollY = (page) => page.evaluate(() => window.scrollY);

// The bottom of the card must not be below the top of a fixed bar.
async function expectAbove(card, bar) {
  const box = await card.boundingBox();
  expect(box.y).toBeGreaterThanOrEqual(0);
  expect(box.y + box.height).toBeLessThanOrEqual((await bar.boundingBox()).y);
}

for (const width of [360, 1440]) {
  test(`the next recipes are added below and take the focus at ${width}`, async ({ page }) => {
    await page.setViewportSize({ width, height: 800 });
    await openHome(page);

    for (const [before, after] of [[24, 48], [48, 60]]) {
      await expect(cardNames(page)).toHaveText(names.slice(0, before));
      await expect(shown(page)).toHaveText(`Показано ${before} з 60`);
      await more(page).focus();
      const y = await scrollY(page);
      await page.keyboard.press('Enter');

      await expect(cardNames(page)).toHaveText(names.slice(0, after));
      await expect(shown(page)).toHaveText(`Показано ${after} з 60`);
      await expect(card(page, before)).toBeFocused();
      // Not 1: a card that ends exactly at the edge loses a fraction to half-pixel rounding.
      await expect(card(page, before)).toBeInViewport({ ratio: 0.99 });
      if (width === 360) {
        await expectAbove(card(page, before), page.locator('.ui-tabbar'));
      }
      expect(await scrollY(page)).toBeGreaterThanOrEqual(y);
    }

    await expect(more(page)).toHaveCount(0);
  });
}

for (const width of [360, 1440]) {
  test(`with a dish in the plan the fixed bars do not cover the new card at ${width}`, async ({ page }) => {
    await page.setViewportSize({ width, height: 800 });
    await page.goto(`${address}/login`);
    await signUp(page);
    await page.getByRole('button', { name: `Додати: ${names[0]}`, exact: true }).click();
    const planbar = page.getByTestId('plan-bar');
    await expect(planbar).toBeVisible();

    // The button just above the plan bar: without a further scroll the new card would be under it.
    await more(page).focus();
    const top = (await planbar.boundingBox()).y;
    await more(page).evaluate((button, top) => window.scrollBy(0, button.getBoundingClientRect().bottom - top + 8), top);
    await page.keyboard.press('Enter');

    await expect(cardNames(page)).toHaveCount(48);
    await expect(card(page, 24)).toBeFocused();
    await expectAbove(card(page, 24), planbar);
    if (width === 360) {
      await expectAbove(card(page, 24), page.locator('.ui-tabbar'));
    }
  });
}

// Delays every Blazor message, both ways, so that the answer to a click arrives late.
async function openSlowHome(page) {
  await page.routeWebSocket(/\/_blazor/, (socket) => {
    const app = socket.connectToServer();
    socket.onMessage((message) => setTimeout(() => app.send(message), 150));
    app.onMessage((message) => setTimeout(() => socket.send(message), 150));
  });
  await openHome(page);
}

// Longer than the round trips between a click and the focus call that follows its render.
const lateFocus = (page) => page.waitForTimeout(1500);

test('a late answer does not take the focus from the search field', async ({ page }) => {
  await openSlowHome(page);
  await more(page).click();
  const search = page.getByLabel('Страва або продукт');
  await search.click();
  const y = await scrollY(page);

  await expect(cardNames(page)).toHaveCount(48);
  await lateFocus(page);
  await expect(search).toBeFocused();
  expect(await scrollY(page)).toBe(y);
});

test('a late answer does not scroll the catalogue behind an open recipe', async ({ page }) => {
  await openSlowHome(page);
  await more(page).click();
  await card(page, 0).click();
  const y = await scrollY(page);

  await expect(page.getByRole('dialog', { name: names[0] })).toBeVisible();
  await expect(cardNames(page)).toHaveCount(48);
  await lateFocus(page);
  expect(await scrollY(page)).toBe(y);
});

test('a late answer does not undo a scroll up', async ({ page }) => {
  await openSlowHome(page);
  await more(page).click();
  // At once, before the answer: far enough that the place of the new cards is below the viewport.
  const y = await page.evaluate(() => {
    window.scrollBy(0, -2000);
    return window.scrollY;
  });

  await expect(cardNames(page)).toHaveCount(48);
  await lateFocus(page);
  await expect(card(page, 24)).toBeFocused();
  expect(await scrollY(page)).toBe(y);
});

test('a double click adds one page, the next press adds another', async ({ page }) => {
  await openSlowHome(page);
  for (const [before, after] of [[24, 48], [48, 60]]) {
    await more(page).dblclick();
    await expect(cardNames(page)).toHaveCount(after);
    await lateFocus(page);
    await expect(cardNames(page)).toHaveCount(after);
    await expect(card(page, before)).toBeFocused();
  }
});

// Safari does not focus a button on click: the focus is then on the body.
test('a click that did not focus the button still moves the focus to the new card', async ({ page }) => {
  await openHome(page);
  await more(page).evaluate((button) => {
    document.activeElement.blur();
    button.click();
  });
  await expect(card(page, 24)).toBeFocused();
});

test('on a phone held sideways the tab bar does not cover the name of the new card', async ({ page }) => {
  await page.setViewportSize({ width: 667, height: 375 });
  await openHome(page);
  await more(page).focus();
  await page.keyboard.press('Enter');

  await expect(card(page, 24)).toBeFocused();
  await expectAbove(card(page, 24).locator('.ui-card-name'), page.locator('.ui-tabbar'));
});

test('a recipe keeps the shown cards and the place; a new query or category starts over', async ({ page }) => {
  await openHome(page);
  await more(page).click();
  await expect(cardNames(page)).toHaveCount(48);

  await card(page, 40).scrollIntoViewIfNeeded();
  const y = await scrollY(page);
  await activate(card(page, 40));
  await expect(page.getByRole('dialog', { name: names[40] })).toBeVisible();
  await page.keyboard.press('Escape');
  await expect(page.getByRole('dialog')).toHaveCount(0);
  await expect(card(page, 40)).toBeFocused();
  await expect(cardNames(page)).toHaveCount(48);
  await expect(shown(page)).toHaveText('Показано 48 з 60');
  expect(await scrollY(page)).toBe(y);

  const search = page.getByLabel('Страва або продукт');
  await search.fill('Тестов');
  await expect(cardNames(page)).toHaveCount(24);
  await expect(shown(page)).toHaveText('Показано 24 з 60');

  await more(page).click();
  await expect(cardNames(page)).toHaveCount(48);
  await page.getByRole('button', { name: 'Супи', exact: true }).click();
  await expect(shown(page)).toHaveText('Показано 24 з 30');
  await expect(cardNames(page)).toHaveText(names.slice(30, 54));

  // Nothing found: only the no-match status speaks.
  await search.fill('ананас');
  await expect(page.getByRole('status').filter({ hasText: 'Нічого не знайшли' })).toBeVisible();
  await expect(shown(page)).toHaveCount(0);
  await expect(more(page)).toHaveCount(0);
});
