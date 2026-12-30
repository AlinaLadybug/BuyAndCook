const { test, expect } = require('@playwright/test');
const { spawn, execFileSync } = require('child_process');
const fs = require('fs');
const net = require('net');
const os = require('os');
const path = require('path');
const { signUp } = require('./account');

// The sample recipes have their own times, so this spec runs servers with made-up ones.
const recipe = (name, totalMinutes, count = 1) => ({
  id: name,
  name,
  totalMinutes,
  ingredients: Array.from({ length: count }, (_, i) => ({ name: `Вигаданий продукт ${i + 1}`, quantity: 1, unit: 'шт' })),
  steps: ['Крок.']
});
const timed = [
  recipe('Тестовий суп швидкий', 30),
  recipe('Тестовий суп довгий', 150),
  recipe('Тестовий суп без часу', null),
  recipe('Тестова страва довга назва', 90, 15),
  ...Array.from({ length: 30 }, (_, i) => recipe(`Тестова страва ${i + 1}`, 45))
];
const untimed = [recipe('Тестовий суп', null), recipe('Тестова страва', null)];
const note = 'Рецепти без вказаного часу не показано.';

let folder;
const servers = [];
let address;
let plainAddress;

const freePort = () =>
  new Promise((resolve) => {
    const probe = net.createServer().listen(0, '127.0.0.1', () => {
      const { port } = probe.address();
      probe.close(() => resolve(port));
    });
  });

async function serve(name, recipes) {
  const file = path.join(folder, `${name}.json`);
  fs.writeFileSync(file, JSON.stringify({ recipes }));
  const url = `http://127.0.0.1:${await freePort()}`;
  // The main server of the run has already built the app. A group of its own, to stop the app with `dotnet run`.
  servers.push(spawn(
    'dotnet',
    ['run', '--no-build', '--project', 'src/BuyAndCook.Web/BuyAndCook.Web.csproj', '--urls', url, '--',
      `Database:Path=${path.join(folder, `${name}.db`)}`, `Recipes:Path=${file}`, 'SilpoMcp:UseStub=true'],
    { cwd: path.join(__dirname, '..'), stdio: 'ignore', detached: process.platform !== 'win32', env: { ...process.env, ASPNETCORE_ENVIRONMENT: 'Development' } }
  ));
  await expect.poll(() => fetch(url).then((r) => r.ok, () => false), { timeout: 50000 }).toBe(true);
  return url;
}

test.beforeAll(async () => {
  folder = fs.mkdtempSync(path.join(os.tmpdir(), 'buyandcook-time-'));
  address = await serve('timed', timed);
  plainAddress = await serve('untimed', untimed);
});

test.afterAll(() => {
  try {
    for (const server of servers) {
      if (!server.pid) continue;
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

const ready = (page) => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });

async function open(page, url) {
  await page.goto(url);
  await ready(page);
}

const time = (page) => page.getByRole('combobox', { name: 'Час' });
const search = (page) => page.getByLabel('Страва або продукт');
const cardNames = (page) => page.locator('.ui-card-name');
const shown = (page) => page.getByRole('status').filter({ hasText: /^Показано/ });
const noMatch = (page) => page.getByRole('status').filter({ hasText: 'Нічого не знайшли' });
const anyTime = (page) => page.getByRole('button', { name: 'Показати з будь-яким часом' });
const parameter = (page, name) => () => new URL(page.url()).searchParams.get(name);

for (const width of [360, 1440]) {
  test.describe(`at ${width}`, () => {
    test.use({ viewport: { width, height: 800 } });

    test('the limit combines with the category and the search', async ({ page }) => {
      await open(page, address);
      await page.getByRole('button', { name: 'Показати ще' }).click();
      await expect(cardNames(page)).toHaveCount(34);
      await expect(page.getByTestId('hero')).toBeVisible();
      await expect(page.getByText(note)).toHaveCount(0);
      // A screen reader hears the line only if its region is on the page before the words are.
      const region = page.locator('.ui-time-note[role="status"]');
      await expect(region).toHaveText('');
      await region.evaluate((element) => { element.dataset.mounted = 'before'; });
      expect((await time(page).boundingBox()).height).toBeGreaterThanOrEqual(44);

      // The keyboard changes a closed select without a mouse.
      await time(page).focus();
      await time(page).selectOption('60');
      await expect(time(page)).toBeFocused();
      await expect(shown(page)).toHaveText('Показано 24 з 31');
      await expect(page.getByTestId('hero')).toHaveCount(0);
      await expect(page.getByText(note)).toBeVisible();
      await expect(region).toHaveText(note);
      await expect(region).toHaveAttribute('data-mounted', 'before');
      await expect.poll(parameter(page, 'time')).toBe('60');

      await page.getByRole('button', { name: 'Супи', exact: true }).click();
      await expect(cardNames(page)).toHaveText(['Тестовий суп швидкий']);
      await expect(page.getByText(note)).toBeVisible();

      await search(page).fill('швидкий');
      await expect(cardNames(page)).toHaveText(['Тестовий суп швидкий']);
      // Nothing without a time matches the rest: nothing to say about it.
      await expect(page.getByText(note)).toHaveCount(0);
      expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width);
    });

    test('no results name the limit; the search and the limit are removed separately', async ({ page }) => {
      await open(page, address);
      await time(page).selectOption('30');
      await search(page).fill('довгий');
      await expect(noMatch(page)).toContainText('Нічого не знайшли за запитом «довгий» з часом до 30 хв');
      await expect(shown(page)).toHaveCount(0);
      await expect(noMatch(page)).toContainText('Спробуй довший час або інший продукт.');

      await page.getByRole('button', { name: 'Очистити пошук' }).click();
      await expect(time(page)).toHaveValue('30');
      await expect(cardNames(page)).toHaveText(['Тестовий суп швидкий']);

      await search(page).fill('довгий');
      await anyTime(page).click();
      await expect(time(page)).toHaveValue('');
      await expect(time(page)).toBeFocused();
      await expect(search(page)).toHaveValue('довгий');
      await expect(cardNames(page)).toHaveText(['Тестовий суп довгий']);
      await expect.poll(parameter(page, 'time')).toBeNull();
      expect(parameter(page, 'q')()).toBe('довгий');
    });

    test('a late answer keeps a newer limit and the focus in the search', async ({ page }) => {
      await page.routeWebSocket(/\/_blazor/, (socket) => {
        const app = socket.connectToServer();
        socket.onMessage((message) => setTimeout(() => app.send(message), 500));
        app.onMessage((message) => setTimeout(() => socket.send(message), 500));
      });
      await open(page, `${address}/?time=30&q=довгий`);
      await anyTime(page).click();
      // Both before the server answers.
      await time(page).selectOption('120');
      await search(page).click();

      // Longer than the round trips that follow the press.
      await page.waitForTimeout(2500);
      await expect(time(page)).toHaveValue('120');
      await expect(search(page)).toBeFocused();
      expect(parameter(page, 'time')()).toBe('120');
    });

    test('the limit stays in the address: reload, a recipe, another page and back', async ({ page }) => {
      await open(page, address);
      await time(page).selectOption('120');
      await expect.poll(parameter(page, 'time')).toBe('120');

      await page.reload();
      await ready(page);
      await expect(time(page)).toHaveValue('120');
      await expect(shown(page)).toHaveText('Показано 24 з 32');

      await page.locator('.ui-card-open').first().click();
      await expect(page.getByRole('dialog')).toBeVisible();
      await expect.poll(parameter(page, 'recipe')).not.toBeNull();
      expect(parameter(page, 'time')()).toBe('120');
      await page.keyboard.press('Escape');
      await expect.poll(parameter(page, 'recipe')).toBeNull();
      expect(parameter(page, 'time')()).toBe('120');

      await page.getByRole('link', { name: 'Допомога' }).click();
      await expect(page).toHaveURL(/\/help/);
      await page.goBack();
      await expect(time(page)).toHaveValue('120');
      await expect(shown(page)).toHaveText('Показано 24 з 32');
    });

    test('an unknown limit is ignored and leaves the address', async ({ page }) => {
      await open(page, `${address}/?time=45&q=суп`);
      await expect(time(page)).toHaveValue('');
      await expect(cardNames(page)).toHaveCount(3);
      await expect.poll(parameter(page, 'time')).toBeNull();
      expect(parameter(page, 'q')()).toBe('суп');
    });

    test('signing in keeps the limit', async ({ page }) => {
      await open(page, address);
      await time(page).selectOption('30');
      await page.getByRole('link', { name: 'Увійти' }).click();
      await signUp(page);
      await expect(time(page)).toHaveValue('30');
      await expect(cardNames(page)).toHaveText(['Тестовий суп швидкий']);
      expect(parameter(page, 'time')()).toBe('30');
    });

    test('a card shows the time only when it fits, and keeps its height', async ({ page }) => {
      await open(page, address);
      const lines = page.locator('.ui-card-meta');
      await expect(lines.nth(0)).toHaveText('1 інгредієнт · 30 хв');
      await expect(lines.nth(2)).toHaveText('1 інгредієнт');
      // Firefox gives equal lines heights that differ in the fifth decimal.
      const heights = await lines.evaluateAll((all) => all.map((line) => line.getBoundingClientRect().height.toFixed(2)));
      expect(new Set(heights).size).toBe(1);
      const [card, line, part] = await lines.nth(3).evaluate((meta) =>
        [meta.closest('.ui-card'), meta, meta.lastElementChild].map((e) => e.getBoundingClientRect().toJSON()));
      if (width === 1440) {
        // On the visible line, all of it inside the card.
        expect(part.top).toBeLessThan(line.top + 1);
        expect(part.bottom).toBeLessThanOrEqual(line.bottom + 1);
        expect(part.left).toBeGreaterThanOrEqual(card.left);
        expect(part.right).toBeLessThanOrEqual(card.right + 0.5);
      } else {
        // Wholly below the visible line, so clipped away.
        expect(part.top).toBeGreaterThanOrEqual(line.bottom - 1);
      }
    });

    test('without a single stated time there is no control', async ({ page }) => {
      await open(page, `${plainAddress}/?time=30`);
      await expect(cardNames(page)).toHaveCount(2);
      await expect(time(page)).toHaveCount(0);
      await expect.poll(parameter(page, 'time')).toBeNull();
    });
  });
}
