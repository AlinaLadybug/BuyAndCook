const { test, expect } = require('@playwright/test');
const { register } = require('./account');
const { recipes } = require('../src/BuyAndCook.Mobile/wwwroot/data/recipes.json');

const plov = recipes.find((recipe) => recipe.id === 'plov-pork');
const ready = (page) => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
const share = (panel) => panel.getByRole('button', { name: 'Поділитися' });
const copied = (panel) => panel.getByRole('status').filter({ hasText: 'Посилання скопійовано' });
const field = (panel) => panel.getByRole('textbox', { name: 'Адреса рецепта' });
const link = (page) => `${new URL(page.url()).origin}/?recipe=${plov.id}`;

async function openRecipe(page, address = `/?recipe=${plov.id}`) {
  await page.goto(address);
  await ready(page);
  const panel = page.getByRole('dialog', { name: plov.name });
  await expect(panel).toBeVisible();
  return panel;
}

// share: 'ok', the name of the error it throws, or null for a browser without it.
async function browser(page, { share, clipboard = true }) {
  await page.addInitScript(({ share, clipboard }) => {
    window.shared = [];
    window.written = [];
    Object.defineProperty(navigator, 'share', {
      configurable: true,
      value: share === null ? undefined : async (data) => {
        window.shared.push(data);
        if (share !== 'ok') throw new DOMException('share', share);
      }
    });
    Object.defineProperty(navigator, 'clipboard', {
      configurable: true,
      value: {
        writeText: async (text) => {
          if (!clipboard) throw new DOMException('refused', 'NotAllowedError');
          window.written.push(text);
        }
      }
    });
  }, { share, clipboard });
}

const shared = (page) => page.evaluate(() => window.shared);
const written = (page) => page.evaluate(() => window.written);

test('shares the title and the address of this recipe alone', async ({ page }) => {
  await browser(page, { share: 'ok' });
  const panel = await openRecipe(page, `/?q=${encodeURIComponent(plov.name)}&utm=x&recipe=${plov.id}`);
  await share(panel).click();
  await expect.poll(() => shared(page)).toEqual([{ title: plov.name, url: link(page) }]);
  expect(await written(page)).toEqual([]);
  await expect(copied(panel)).toHaveCount(0);
});

test('without the share sheet copies the address', async ({ page }) => {
  await browser(page, { share: null });
  const panel = await openRecipe(page);
  await share(panel).click();
  await expect(copied(panel)).toBeVisible();
  expect(await written(page)).toEqual([link(page)]);
  await expect(field(panel)).toBeHidden();

  // The message belongs to the recipe it was said about.
  await panel.getByRole('button', { name: 'Закрити' }).click();
  await page.getByTestId('recipe-card').getByRole('button', { name: plov.name, exact: true }).first().click();
  await expect(share(panel)).toBeVisible();
  await expect(copied(panel)).toHaveCount(0);
});

test('a recipe reopened before the close is rendered starts clean', async ({ page }) => {
  await browser(page, { share: null });
  // A slow server: the recipe is opened again before the render of the close arrives.
  await page.routeWebSocket(/\/_blazor/, (socket) => {
    const app = socket.connectToServer();
    socket.onMessage((message) => setTimeout(() => app.send(message), 500));
    app.onMessage((message) => setTimeout(() => socket.send(message), 500));
  });
  await page.goto('/');
  await ready(page);
  const salad = recipes.find((recipe) => recipe.id === 'greek-salad');
  const card = page.getByTestId('recipe-card').getByRole('button', { name: salad.name, exact: true });
  const panel = page.getByRole('dialog', { name: salad.name });
  await card.click();
  await share(panel).click();
  await expect(copied(panel)).toBeVisible();
  // The status of the servings is announced when its text changes in place, so it must be a new one.
  const portions = panel.locator('.ui-portions');
  await portions.evaluate((element) => { element.dataset.opening = 'first'; });

  await panel.getByRole('button', { name: 'Закрити' }).click();
  await card.click();
  // The old content still stands in the closed panel: the render of the close has not arrived.
  await expect(page.locator('.ui-recipe-panel [data-share-status]')).toHaveText('Посилання скопійовано', { timeout: 100 });

  await expect(share(panel)).toBeVisible();
  await expect(copied(panel)).toHaveCount(0);
  await expect(portions).not.toHaveAttribute('data-opening', 'first');
});

test('closing the share sheet says nothing', async ({ page }) => {
  await browser(page, { share: 'AbortError' });
  const panel = await openRecipe(page);
  await share(panel).click();
  await expect.poll(async () => (await shared(page)).length).toBe(1);
  await page.waitForTimeout(300);
  expect(await written(page)).toEqual([]);
  await expect(panel.getByRole('status').filter({ hasText: /\S/ })).toHaveCount(0);
  await expect(field(panel)).toBeHidden();
});

test('a second press while the share sheet is open copies nothing', async ({ page }) => {
  await browser(page, { share: 'InvalidStateError' });
  const panel = await openRecipe(page);
  await share(panel).click();
  await expect.poll(async () => (await shared(page)).length).toBe(1);
  await page.waitForTimeout(300);
  expect(await written(page)).toEqual([]);
  await expect(panel.getByRole('status').filter({ hasText: /\S/ })).toHaveCount(0);
  await expect(field(panel)).toBeHidden();
});

test('a share that fails copies the address', async ({ page }) => {
  await browser(page, { share: 'NotAllowedError' });
  const panel = await openRecipe(page);
  await share(panel).click();
  await expect(copied(panel)).toBeVisible();
  expect(await written(page)).toEqual([link(page)]);
});

test('when copying is refused too, shows the selected address', async ({ page }) => {
  await browser(page, { share: 'NotAllowedError', clipboard: false });
  const panel = await openRecipe(page);
  await share(panel).click();
  await expect(field(panel)).toBeFocused();
  await expect(field(panel)).toHaveValue(link(page));
  await expect(field(panel)).toHaveJSProperty('readOnly', true);
  await expect(panel.getByText('Адреса рецепта', { exact: true })).toBeVisible();
  expect(await field(panel).evaluate((el) => el.value.slice(el.selectionStart, el.selectionEnd))).toBe(link(page));
  await expect(panel.getByRole('status').filter({ hasText: 'Браузер не дав скопіювати.' })).toBeVisible();
});

for (const width of [320, 360, 768, 1440]) {
  test(`the recipe actions fit at ${width}px`, async ({ page }, info) => {
    await browser(page, { share: null, clipboard: false });
    await page.setViewportSize({ width, height: 900 });
    const panel = await openRecipe(page);
    await share(panel).click();
    await expect(field(panel)).toBeVisible();
    const overflow = await panel.evaluate((root) =>
      [document.documentElement, root.querySelector('.ui-panel-scroll')].map((el) => el.scrollWidth - el.clientWidth));
    expect(Math.max(...overflow)).toBeLessThanOrEqual(0);
    await expect(panel.locator('.ui-btn-lime')).toHaveCount(1);
    for (const name of ['Поділитися', 'Надрукувати']) {
      expect((await panel.getByRole('button', { name }).boundingBox()).height).toBeGreaterThanOrEqual(43.9);
    }
    await page.screenshot({ path: info.outputPath(`recipe-${width}.png`) });
  });
}

// page.pdf, and so the number of sheets, exists only in Chromium.
const hasPdf = (page) => page.context().browser().browserType().name() === 'chromium';
const pageCount = async (page, options) => (await page.pdf(options)).toString('latin1').match(/\/Type\s*\/Page\b/g).length;

// What the paper carries: the text that is displayed in the print media.
async function paper(page) {
  await page.emulateMedia({ media: 'print' });
  return page.locator('body').innerText();
}

async function expectOnlyRecipe(page, info, name) {
  const text = await paper(page);
  for (const shown of [plov.name, `Автор: ${plov.author}`, 'Інгредієнти', `Джерело: ${plov.sourceUrl}`]) {
    expect(text).toContain(shown);
  }
  for (const ingredient of plov.ingredients) {
    expect(text).toContain(ingredient.name);
  }
  for (const hidden of ['Що готуємо', 'Страва дня', 'Сирники', 'Поділитися', 'Надрукувати', 'Додати в план', 'Прибрати з плану',
    'Зберегти', 'Увійти', 'видно після входу', 'Рецепт на Cookpad', 'Список покупок', 'Сільпо', 'Допомога']) {
    expect(text).not.toContain(hidden);
  }
  await expect(page.getByRole('dialog', { name: plov.name }).locator('.ui-panel-photo')).toBeHidden();
  if (hasPdf(page)) await page.pdf({ path: info.outputPath(`${name}.pdf`), format: 'A5' });
  else info.annotations.push({ type: 'not checked', description: 'the number of sheets: page.pdf exists only in Chromium' });
  await page.screenshot({ path: info.outputPath(`${name}.png`), fullPage: true });
  return text;
}

test('a guest prints the recipe without steps', async ({ page }, info) => {
  await page.addInitScript(() => { window.print = () => { window.printed = (window.printed || 0) + 1; }; });
  const panel = await openRecipe(page);
  await panel.getByRole('button', { name: 'Надрукувати' }).click();
  expect(await page.evaluate(() => window.printed)).toBe(1);

  const text = await expectOnlyRecipe(page, info, 'guest');
  expect(text).not.toContain('Приготування');
  const html = await page.content();
  for (const step of plov.steps) {
    expect(html).not.toContain(step);
  }
});

test('a signed-in person prints the steps, over several pages, also from the list', async ({ page }, info) => {
  await register(page);
  let panel = await openRecipe(page);
  await panel.getByRole('button', { name: 'Додати в план' }).click();
  await expect(panel.getByRole('button', { name: 'Прибрати з плану' })).toBeVisible();

  let text = await expectOnlyRecipe(page, info, 'signed-in');
  expect(text).toContain('Приготування');
  for (const step of plov.steps) {
    expect(text).toContain(step);
  }
  // Step numbers are black on paper too.
  expect(await panel.locator('.ui-steps li').first().evaluate((el) => getComputedStyle(el, '::before').color)).toBe('rgb(0, 0, 0)');
  // A long recipe is not cut off: the sheets are added.
  if (hasPdf(page)) {
    const sheets = await pageCount(page, { format: 'A5' });
    await panel.locator('.ui-steps li').first().evaluate((el) => el.textContent = 'Довгий крок приготування. '.repeat(600));
    expect(await pageCount(page, { format: 'A5' })).toBeGreaterThan(sheets + 5);
  }
  await page.emulateMedia({ media: 'screen' });

  // Opened from the list, the recipe lies over it: the paper gets the recipe.
  await panel.getByRole('button', { name: 'Закрити' }).click();
  await page.getByTestId('plan-bar').getByRole('button', { name: 'Відкрити список' }).click();
  const list = page.getByRole('dialog', { name: 'Список покупок' });
  await list.getByTestId('shopping-list').getByRole('button', { name: plov.name }).first().click();
  panel = page.getByRole('dialog', { name: plov.name });
  await expect(panel).toBeVisible();
  await expectOnlyRecipe(page, info, 'from-list');
  await page.emulateMedia({ media: 'screen' });

  // And the list prints as before once the recipe is closed.
  await panel.getByRole('button', { name: 'Закрити' }).click();
  await expect(panel).toBeHidden();
  text = await paper(page);
  expect(text).toContain('Список покупок');
  expect(text).toContain(plov.ingredients[0].name);
  for (const hidden of [`Автор: ${plov.author}`, 'Приготування', 'Джерело:', 'Поділитися', 'Надрукувати']) {
    expect(text).not.toContain(hidden);
  }
});
