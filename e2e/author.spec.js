const { test, expect } = require('@playwright/test');
const { spawn, execFileSync } = require('child_process');
const fs = require('fs');
const net = require('net');
const os = require('os');
const path = require('path');
const { tabKey, signUp } = require('./account');
const { recipes } = require('../src/BuyAndCook.Mobile/wwwroot/data/recipes.json');

const borscht = recipes.find((recipe) => recipe.id === 'borscht-ua');

const ready = (page) => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
const search = (page) => page.getByLabel('Страва або продукт');
const cardNames = (page) => page.locator('.ui-card-name');
const panel = (page) => page.getByRole('dialog', { name: borscht.name });
const authorLink = (page) => panel(page).getByRole('link', { name: `${borscht.author}, усі рецепти автора` });
const heading = (page) => page.getByRole('heading', { name: `Рецепти автора: ${borscht.author}` });
const allAuthors = (page) => page.getByRole('button', { name: 'Показати всіх авторів' });
const parameter = (page, name) => () => new URL(page.url()).searchParams.get(name);
const byBorschtAuthor = recipes.filter((recipe) => recipe.author === borscht.author).map((recipe) => recipe.name);

async function open(page, url) {
  await page.goto(url);
  await ready(page);
}

test.describe('the pressed category at 320', () => {
  test.use({ viewport: { width: 320, height: 640 } });

  const tabs = (page) => page.getByRole('group', { name: 'Категорії' });
  const tab = (page, name) => tabs(page).getByRole('button', { name, exact: true });
  const scrolled = (page) => tabs(page).evaluate((row) => row.scrollLeft);

  async function expectInRow(page, name) {
    await expect(tab(page, name)).toHaveAttribute('aria-pressed', 'true');
    await expect.poll(() => tab(page, name).evaluate((button) => {
      const box = button.getBoundingClientRect();
      const row = button.parentElement.getBoundingClientRect();
      return box.left >= row.left && box.right <= row.right;
    })).toBe(true);
    expect(await page.evaluate(() => scrollY)).toBe(0);
  }

  test('is brought into view after a reload and Back; a scroll by hand stays', async ({ page }) => {
    // Visible as it is: nothing moves.
    await open(page, '/?category=soups');
    await expectInRow(page, 'Супи');
    expect(await scrolled(page)).toBe(0);

    await open(page, '/?category=vegetables');
    await page.reload();
    await ready(page);
    await expectInRow(page, 'Овочі');
    // Where a load leaves it: on the page heading.
    await expect(page.getByRole('heading', { level: 1 })).toBeFocused();

    await page.locator('.ui-tabbar').getByRole('link', { name: 'Рецепти' }).click();
    await expectInRow(page, 'Усі');
    await page.goBack();
    await expectInRow(page, 'Овочі');

    await tabs(page).evaluate((row) => { row.scrollLeft = 0; });
    await search(page).pressSequentially('са');
    await expect.poll(parameter(page, 'q')).toBe('са');
    expect(await scrolled(page)).toBe(0);
  });
});

for (const width of [360, 1440]) {
  test.describe(`at ${width}`, () => {
    test.use({ viewport: { width, height: 800 } });

    test('every apostrophe finds the same recipes', async ({ page }) => {
      await open(page, '/');
      await search(page).fill("м'ясо");
      await expect(cardNames(page).filter({ hasText: borscht.name })).toHaveCount(1);
      const found = await cardNames(page).allTextContents();

      for (const sign of ['’', 'ʼ', '`']) {
        await search(page).fill('');
        await expect(cardNames(page)).not.toHaveCount(found.length);
        await search(page).fill(`м${sign}ясо`);
        await expect(cardNames(page)).toHaveText(found);
      }
    });

    test('the author link leads to their recipes; Back and a reload keep the way', async ({ page, browserName }) => {
      await open(page, '/');
      await search(page).fill('борщ');
      await expect.poll(parameter(page, 'q')).toBe('борщ');
      await page.getByRole('button', { name: borscht.name }).first().click();
      await expect(panel(page)).toBeVisible();

      // Not the link to the original.
      const link = authorLink(page);
      await expect(link).toHaveText(borscht.author);
      await expect(link).not.toHaveAttribute('target', /.*/);
      const box = await link.boundingBox();
      expect(Math.round(box.height)).toBeGreaterThanOrEqual(44);
      expect(Math.round(box.width)).toBeGreaterThanOrEqual(44);

      // By keyboard alone, from the control before it.
      for (let i = 0; i < 10 && !(await link.evaluate((a) => a === document.activeElement)); i++) {
        await page.keyboard.press(tabKey(page));
      }
      await expect(link).toBeFocused();
      await page.keyboard.press('Enter');

      await expect(panel(page)).toBeHidden();
      await expect(heading(page)).toBeFocused();
      await expect(heading(page)).toBeInViewport();
      await expect.poll(parameter(page, 'author')).toBe(borscht.author);
      await expect.poll(parameter(page, 'recipe')).toBeNull();
      expect(parameter(page, 'q')()).toBeNull();
      await expect(search(page)).toHaveValue('');
      await expect(cardNames(page)).toHaveText([borscht.name]);
      expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width);

      await page.goBack();
      await expect(panel(page)).toBeVisible();
      await expect(heading(page)).toHaveCount(0);
      expect(parameter(page, 'author')()).toBeNull();
      await expect(search(page)).toHaveValue('борщ');
      await page.goForward();
      await expect(panel(page)).toBeHidden();
      await expect(heading(page)).toBeVisible();

      await page.reload();
      await ready(page);
      await expect(heading(page)).toBeVisible();
      await expect(cardNames(page)).toHaveText([borscht.name]);
      // Playwright's Firefox adds a history entry on reload, after a plain pushState too.
      if (browserName !== 'firefox') {
        await page.goBack();
        await expect(panel(page)).toBeVisible();
        await expect(search(page)).toHaveValue('борщ');
      }
    });

    test('the filter combines with the search and is removed by one button', async ({ page }) => {
      await open(page, `/?author=${encodeURIComponent(borscht.author)}`);
      await expect(cardNames(page)).toHaveText(byBorschtAuthor);
      await expect(page.getByTestId('hero')).toHaveCount(0);

      await search(page).fill('сирник');
      await expect(cardNames(page)).toHaveCount(0);
      await expect(page.getByRole('status').filter({ hasText: 'Нічого не знайшли' })).toBeVisible();
      expect(parameter(page, 'author')()).toBe(borscht.author);
      await search(page).fill('');
      await expect(cardNames(page)).toHaveText(byBorschtAuthor);

      await allAuthors(page).focus();
      await page.keyboard.press('Enter');
      await expect(heading(page)).toHaveCount(0);
      await expect(page.getByRole('heading', { level: 1 })).toBeFocused();
      await expect.poll(parameter(page, 'author')).toBeNull();
      await expect(cardNames(page)).toHaveCount(recipes.length);
    });

    test('a double click on the author adds one step to Back', async ({ page }) => {
      // A slow answer: the second click comes while the panel is still open.
      await page.routeWebSocket(/\/_blazor/, (socket) => {
        const app = socket.connectToServer();
        socket.onMessage((message) => setTimeout(() => app.send(message), 300));
        app.onMessage((message) => setTimeout(() => socket.send(message), 300));
      });
      await open(page, `/?recipe=${borscht.id}`);
      await authorLink(page).dblclick();
      await expect(heading(page)).toBeVisible();
      await expect(panel(page)).toBeHidden();

      await page.goBack();
      await expect(panel(page)).toBeVisible();
      expect(parameter(page, 'author')()).toBeNull();
    });

    test('Enter twice on the author adds one step to Back', async ({ page }) => {
      await page.routeWebSocket(/\/_blazor/, (socket) => {
        const app = socket.connectToServer();
        socket.onMessage((message) => setTimeout(() => app.send(message), 300));
        app.onMessage((message) => setTimeout(() => socket.send(message), 300));
      });
      await open(page, `/?recipe=${borscht.id}`);
      await authorLink(page).focus();
      await page.keyboard.press('Enter');
      await page.keyboard.press('Enter');
      await expect(panel(page)).toBeHidden();

      await page.goBack();
      await expect(panel(page)).toBeVisible();
      expect(parameter(page, 'author')()).toBeNull();
    });

    test('an unknown author finds nothing and has a way out', async ({ page }) => {
      await open(page, `/?author=${encodeURIComponent('Немає такого')}`);
      await expect(page.getByRole('heading', { name: 'Рецепти автора: Немає такого' })).toBeVisible();
      await expect(page.getByRole('status').filter({ hasText: 'Нічого не знайшли' })).toBeVisible();
      await expect(cardNames(page)).toHaveCount(0);

      await allAuthors(page).click();
      await expect(cardNames(page)).toHaveCount(recipes.length);
    });
  });
}

// The panel is gone before the second press: it lands on what was behind.
for (const way of ['mouse', 'touch']) {
  test.describe(`a double ${way} press`, () => {
    test.use({ viewport: { width: 390, height: 664 }, hasTouch: true });

    test('on the author does not press what was behind the panel', async ({ page }) => {
      await open(page, `/?recipe=${borscht.id}`);
      // The sheet slides in: measured once it stands still.
      let box;
      await expect.poll(async () => {
        const before = box?.y;
        box = await authorLink(page).boundingBox();
        return box.y === before;
      }, { intervals: [200] }).toBe(true);
      const point = [box.x + box.width / 2, box.y + box.height / 2];
      const press = () => (way === 'mouse' ? page.mouse : page.touchscreen)[way === 'mouse' ? 'click' : 'tap'](...point);

      await press();
      await page.waitForFunction(() => document.activeElement?.matches('.ui-author h2'));
      // Something to press is there now.
      expect(await page.evaluate(([x, y]) => !!document.elementFromPoint(x, y).closest('.ui-card, button, a'), point)).toBe(true);
      await press();
      await page.waitForTimeout(700);
      await expect(page.getByRole('dialog')).toHaveCount(0);
      expect(parameter(page, 'recipe')()).toBeNull();

      // A later press works as usual.
      await page.locator('.ui-card-open').first().click();
      await expect(panel(page)).toBeVisible();
    });
  });
}

test.describe('at 320', () => {
  test.use({ viewport: { width: 320, height: 568 } });

  test('the button that removes the filter is on the screen after the link', async ({ page }) => {
    await open(page, `/?recipe=${borscht.id}`);
    await authorLink(page).click();
    await expect(heading(page)).toBeFocused();
    const bar = await page.locator('.ui-tabbar').boundingBox();
    await expect.poll(async () => {
      const button = await allAuthors(page).boundingBox();
      return button.y >= 0 && button.y + button.height <= bar.y;
    }).toBe(true);
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(320);
  });
});

// Signs that mean something in an address. No sample recipe has them, so a server of its own.
test.describe('a name with signs of an address', () => {
  const name = 'Вигаданий "Кухар" & Co #1 + 100% Д\'Арк?=';
  const dish = 'Тестовий суп';
  const second = 'Тестовий пиріг';
  let folder;
  let server;
  let url;

  test.beforeAll(async () => {
    folder = fs.mkdtempSync(path.join(os.tmpdir(), 'buyandcook-author-'));
    const file = path.join(folder, 'recipes.json');
    const recipe = (id, author, totalMinutes) => ({ id, name: id, author, totalMinutes, ingredients: [{ name: 'Вигаданий продукт', quantity: 1, unit: 'шт' }], steps: ['Крок.'] });
    fs.writeFileSync(file, JSON.stringify({ recipes: [recipe(dish, name, 20), recipe(second, name, 90), recipe('Тестова страва', undefined, 20)] }));
    const port = await new Promise((resolve) => {
      const probe = net.createServer().listen(0, '127.0.0.1', () => {
        const { port } = probe.address();
        probe.close(() => resolve(port));
      });
    });
    url = `http://127.0.0.1:${port}`;
    // The main server of the run has already built the app. A group of its own, to stop the app with `dotnet run`.
    server = spawn(
      'dotnet',
      ['run', '--no-build', '--project', 'src/BuyAndCook.Web/BuyAndCook.Web.csproj', '--urls', url, '--',
        `Database:Path=${path.join(folder, 'author.db')}`, `Recipes:Path=${file}`, 'SilpoMcp:UseStub=true'],
      { cwd: path.join(__dirname, '..'), stdio: 'ignore', detached: process.platform !== 'win32', env: { ...process.env, ASPNETCORE_ENVIRONMENT: 'Development' } }
    );
    await expect.poll(() => fetch(url).then((r) => r.ok, () => false), { timeout: 50000 }).toBe(true);
  });

  test.afterAll(() => {
    try {
      if (server?.pid) {
        if (process.platform === 'win32') execFileSync('taskkill', ['/pid', String(server.pid), '/t', '/f']);
        else process.kill(-server.pid);
      }
    } finally {
      fs.rmSync(folder, { recursive: true, force: true });
    }
  });

  test('goes through the link, a rewrite of the address and a reload unchanged', async ({ page }) => {
    const shown = page.getByRole('heading', { name: `Рецепти автора: ${name}`, exact: true });
    await open(page, url);
    await page.getByRole('button', { name: 'Тестова страва', exact: true }).click();
    // A recipe without an author shows nothing of it.
    await expect(page.getByRole('dialog')).toBeVisible();
    await expect(page.getByRole('dialog').getByText('Автор')).toHaveCount(0);
    await page.keyboard.press('Escape');

    await page.getByRole('button', { name: dish, exact: true }).click();
    await page.getByRole('dialog').getByRole('link', { name: `${name}, усі рецепти автора` }).click();
    await expect(shown).toBeVisible();
    await expect(cardNames(page)).toHaveText([dish, second]);
    expect(parameter(page, 'author')()).toBe(name);

    await search(page).fill('суп');
    await expect.poll(parameter(page, 'q')).toBe('суп');
    expect(parameter(page, 'author')()).toBe(name);
    // A guest comes back to the same author after signing in.
    const login = await page.getByRole('link', { name: 'Увійти' }).getAttribute('href');
    expect(new URL(new URL(login, url).searchParams.get('returnUrl'), url).searchParams.get('author')).toBe(name);

    await page.reload();
    await ready(page);
    await expect(shown).toBeVisible();
    await expect(cardNames(page)).toHaveText([dish]);
  });

  test('a soup, the author, their pie, Back and Forward show all of them', async ({ page }) => {
    await open(page, url);
    await page.getByRole('button', { name: 'Супи', exact: true }).click();
    await expect.poll(parameter(page, 'category')).toBe('soups');
    await page.getByRole('button', { name: dish, exact: true }).click();
    await page.getByRole('dialog').getByRole('link', { name: `${name}, усі рецепти автора` }).click();
    await page.getByRole('button', { name: second, exact: true }).click();
    await expect.poll(parameter(page, 'recipe')).toBe(second);

    await page.goBack();
    await expect(page.getByRole('dialog', { name: dish })).toBeVisible();
    await page.goForward();
    await expect(page.getByRole('dialog', { name: second })).toBeVisible();
    await page.keyboard.press('Escape');
    await expect(page.getByRole('button', { name: 'Усі', exact: true })).toHaveAttribute('aria-pressed', 'true');
    await expect(cardNames(page)).toHaveText([dish, second]);
  });

  test('the category stays in the address: a direct link, a reload, an unknown value', async ({ page }) => {
    const category = (label) => page.getByRole('button', { name: label, exact: true });
    await open(page, `${url}/?category=soups&time=30&q=суп&author=${encodeURIComponent(name)}`);
    for (let i = 0; i < 2; i++) {
      await expect(category('Супи')).toHaveAttribute('aria-pressed', 'true');
      await expect(page.getByRole('combobox', { name: 'Час' })).toHaveValue('30');
      await expect(search(page)).toHaveValue('суп');
      await expect(cardNames(page)).toHaveText([dish]);
      await page.reload();
      await ready(page);
    }
    await category('Усі').click();
    await expect.poll(parameter(page, 'category')).toBeNull();

    await open(page, `${url}/?category=nothing&q=суп`);
    await expect(category('Усі')).toHaveAttribute('aria-pressed', 'true');
    await expect(cardNames(page)).toHaveText([dish]);
    await expect.poll(parameter(page, 'category')).toBeNull();
  });

  for (const way of ['Увійти', 'Список']) {
    test(`signing in through «${way}» keeps the filters`, async ({ page }) => {
      await open(page, `${url}/?category=soups&time=30&q=суп&author=${encodeURIComponent(name)}`);
      const control = way === 'Увійти' ? page.getByRole('link', { name: way }) : page.getByRole('button', { name: way }).filter({ visible: true });
      await control.click();
      await signUp(page);
      if (way === 'Список') {
        await expect(page.getByRole('dialog', { name: 'Список покупок' })).toBeVisible();
        await page.keyboard.press('Escape');
      }
      await expect(page.getByRole('button', { name: 'Супи', exact: true })).toHaveAttribute('aria-pressed', 'true');
      await expect(page.getByRole('combobox', { name: 'Час' })).toHaveValue('30');
      await expect(search(page)).toHaveValue('суп');
      await expect(cardNames(page)).toHaveText([dish]);
      expect(parameter(page, 'author')()).toBe(name);
    });
  }

  test('an own recipe is found by its author link too', async ({ page }) => {
    await page.goto(`${url}/login`);
    await signUp(page);
    await page.goto(`${url}/recipes/new`);
    const own = 'Тестова своя каша';
    await page.getByRole('textbox', { name: 'Назва рецепта', exact: true }).fill(own);
    await page.getByRole('textbox', { name: 'Автор', exact: true }).fill(name);
    await page.getByRole('combobox', { name: 'Інгредієнт 1: назва', exact: true }).fill('олія');
    await page.getByRole('button', { name: 'Зберегти рецепт' }).click();
    const dialog = page.getByRole('dialog', { name: own });
    await dialog.getByRole('link', { name: `${name}, усі рецепти автора` }).click();
    // Own recipes first.
    await expect(cardNames(page)).toHaveText([own, dish, second]);
  });

  test('the link shows all of them whatever was chosen; Back brings the choice back', async ({ page }) => {
    const time = page.getByRole('combobox', { name: 'Час' });
    const category = (label) => page.getByRole('button', { name: label, exact: true });
    await open(page, url);
    await category('Супи').click();
    await time.selectOption('30');
    await search(page).fill('суп');
    await expect(cardNames(page)).toHaveText([dish]);
    await page.getByRole('button', { name: dish, exact: true }).click();

    const link = page.getByRole('dialog').getByRole('link', { name: `${name}, усі рецепти автора` });
    // The same clean address for a new tab.
    expect([...new URL(await link.getAttribute('href'), url).searchParams]).toEqual([['author', name]]);
    await link.click();
    await expect(cardNames(page)).toHaveText([dish, second]);
    await expect(search(page)).toHaveValue('');
    await expect(time).toHaveValue('');
    await expect(category('Усі')).toHaveAttribute('aria-pressed', 'true');
    // The filters still combine with the author.
    await category('Тісто').click();
    await expect(cardNames(page)).toHaveText([second]);

    await expect.poll(parameter(page, 'category')).toBe('dough');

    await page.goBack();
    await expect(page.getByRole('dialog')).toBeVisible();
    await page.keyboard.press('Escape');
    await expect(category('Супи')).toHaveAttribute('aria-pressed', 'true');
    await expect(time).toHaveValue('30');
    await expect(search(page)).toHaveValue('суп');
    await expect(cardNames(page)).toHaveText([dish]);
    expect(parameter(page, 'category')()).toBe('soups');

    await page.goForward();
    await expect(category('Тісто')).toHaveAttribute('aria-pressed', 'true');
    await expect(cardNames(page)).toHaveText([second]);
  });
});
