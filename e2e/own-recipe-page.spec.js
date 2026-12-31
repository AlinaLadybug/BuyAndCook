const { test, expect } = require('@playwright/test');
const os = require('os');
const path = require('path');
const { DatabaseSync } = require('node:sqlite');
const { register, pastRepeat } = require('./account');

// The server's own database, as playwright.config.js names it.
const database = process.env.BUYANDCOOK_DB_PATH || path.join(os.tmpdir(), 'buyandcook-e2e', 'buyandcook-e2e.db');
const open = () => new DatabaseSync(database);
const run = (sql) => {
  const db = open();
  try {
    db.exec(sql);
  } finally {
    db.close();
  }
};

const ready = (page) => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
const field = (page, name) => page.getByRole('textbox', { name, exact: true });
const save = (page) => page.getByRole('button', { name: 'Зберегти рецепт' });
const nameField = (page) => field(page, 'Назва рецепта');
const ingredient = (page, n) => page.getByRole('combobox', { name: `Інгредієнт ${n}: назва`, exact: true });

async function openForm(page) {
  await page.goto('/recipes/new');
  await expect(nameField(page)).toBeEnabled();
}

// DESIGN.md: no sideways scrolling, targets from 44px, one h1, one lime button.
async function expectUiRules(page) {
  expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0);
  const targets = page.locator('.ui main').locator('button, input, select, textarea, a.ui-btn, a.ui-link').filter({ visible: true });
  const small = await targets.evaluateAll((elements) => elements
    .filter((el) => el.getBoundingClientRect().height < 43.9 || el.getBoundingClientRect().width < 43.9)
    .map((el) => `${el.outerHTML.slice(0, 80)}: ${el.getBoundingClientRect().height}`));
  expect(small).toEqual([]);
  await expect(page.locator('h1')).toHaveCount(1);
  expect(await page.locator('.ui main .ui-btn-lime').count()).toBeLessThanOrEqual(1);
}

for (const width of [360, 1440]) {
  test.describe(`at ${width}px`, () => {
    test.use({ viewport: { width, height: 800 } });

    test('adding by hand and from a list, finding, shopping and deleting', async ({ page }) => {
      page.setDefaultTimeout(10000);
      await register(page);
      const name = 'Каша бабусі Галі';

      await page.goto('/saved');
      await ready(page);
      await expect(page.getByText('Своїх рецептів ще немає.')).toBeVisible();
      await page.goto('/');
      await ready(page);
      await page.getByRole('main').getByRole('link', { name: 'Додати свій рецепт' }).click();
      await expect(page).toHaveTitle('Додати свій рецепт · BuyAndCook');
      await expect(nameField(page)).toBeEnabled();
      await expectUiRules(page);

      await nameField(page).fill(name);
      await ingredient(page, 1).fill('олія');
      await field(page, 'Інгредієнт 1: кількість').fill('2');
      await page.getByRole('combobox', { name: 'Інгредієнт 1: одиниця' }).selectOption('ст. л.');
      await expect(page.locator('#ingredient-names option[value="Олія"]')).toHaveCount(1);

      await page.getByRole('button', { name: 'Додати інгредієнт' }).click();
      await expect(ingredient(page, 2)).toBeFocused();
      await page.getByRole('button', { name: 'Інгредієнт 2: прибрати' }).click();
      await expect(page.getByRole('group', { name: /^Інгредієнт \d/ })).toHaveCount(1);

      await page.getByRole('textbox', { name: /^Вставити списком/ }).fill('Лемінці - 1,5 кг\nжменя чогось\n½ ч. л. солі');
      await page.getByRole('button', { name: 'Додати з тексту' }).click();
      await expect(page.getByRole('group', { name: /^Інгредієнт \d/ })).toHaveCount(4);
      await expect(ingredient(page, 2)).toHaveValue('Лемінці');
      await expect(field(page, 'Інгредієнт 2: кількість')).toHaveValue('1,5');
      await expect(ingredient(page, 3)).toHaveValue('жменя чогось');
      await expect(page.getByRole('group', { name: 'Інгредієнт 3' })).toContainText('Кількість не розпізнано');
      await expect(field(page, 'Інгредієнт 4: кількість')).toHaveValue('0,5');
      await page.getByRole('combobox', { name: 'Інгредієнт 3: одиниця' }).selectOption('інша');
      await field(page, 'Інгредієнт 3: своя одиниця').fill('в’язка');

      await field(page, 'Крок 1').fill('Звари.');
      await page.getByRole('button', { name: 'Додати крок' }).click();
      await field(page, 'Крок 2').fill('Подай.');
      await field(page, 'Порції').fill('4');
      await field(page, 'Час: години').fill('1');
      await field(page, 'Час: хвилини').fill('5');
      await expectUiRules(page);
      await page.screenshot({ path: test.info().outputPath('form.png'), fullPage: true });

      await save(page).click();
      const panel = page.getByRole('dialog', { name });
      await expect(panel.getByRole('status').filter({ hasText: 'Рецепт збережено' })).toBeVisible();
      await expect(panel).toContainText('1 год 5 хв');
      await expect(panel).toContainText('Подай.');
      await expect(page).toHaveURL((url) => url.searchParams.get('recipe')?.startsWith('own-') && !url.searchParams.has('added'));
      await panel.getByRole('button', { name: 'Додати в план' }).click();
      await expect(panel.getByRole('button', { name: 'Прибрати з плану' })).toBeVisible();
      await panel.getByRole('button', { name: `Зберегти: ${name}` }).click();
      await expect(panel.getByRole('button', { name: `Збережено: ${name}` })).toBeVisible();
      await page.keyboard.press('Escape');

      const first = page.getByTestId('recipe-card').first();
      await expect(first).toContainText(name);
      await expect(first).toContainText('Мій');
      await page.screenshot({ path: test.info().outputPath('home.png') });
      // A category narrows own recipes too.
      await page.getByRole('button', { name: 'Супи', exact: true }).click();
      await expect(page.getByTestId('recipe-card').filter({ hasText: name })).toHaveCount(0);
      await page.getByRole('button', { name: 'Усі', exact: true }).click();

      // "олія" merges with the catalogue's "Олія".
      await page.getByTestId('recipe-card').filter({ hasText: 'Плов' }).getByRole('button', { name: 'Додати: Плов' }).click();
      await page.getByRole('button', { name: 'Відкрити список' }).click();
      const oil = page.getByTestId('shopping-list').getByRole('listitem').filter({ has: page.getByRole('checkbox', { name: 'Олія', exact: true }) });
      await expect(oil).toHaveCount(1);
      await expect(oil).toContainText('5 ст. л.');
      await page.keyboard.press('Escape');

      await page.goto('/saved');
      await ready(page);
      const mine = page.getByRole('region', { name: 'Мої рецепти' });
      await expect(mine.getByRole('link', { name })).toBeVisible();
      await expectUiRules(page);
      await page.screenshot({ path: test.info().outputPath('saved.png'), fullPage: true });
      await mine.getByRole('link', { name }).click();
      await expect(panel).toBeVisible();

      const question = panel.getByRole('alertdialog');
      await panel.getByRole('button', { name: 'Видалити рецепт' }).click();
      await expect(question).toContainText('із плану, календаря та збережених');
      await pastRepeat(page);
      await question.getByRole('button', { name: 'Залишити' }).click();
      await expect(question).toHaveCount(0);
      await expect(panel).toBeVisible();
      await pastRepeat(page);
      await panel.getByRole('button', { name: 'Видалити рецепт' }).click();
      await pastRepeat(page);
      await question.getByRole('button', { name: 'Видалити', exact: true }).click();
      await expect(panel).toBeHidden();
      await expect(page.getByRole('status').filter({ hasText: 'Рецепт видалено' })).toBeVisible();
      await expect(page.getByRole('heading', { level: 1 })).toBeFocused();
      await expect(page.getByTestId('recipe-card').filter({ hasText: name })).toHaveCount(0);
      await expect(page.getByTestId('plan-bar')).toContainText('1 страва');
      await expect(page).toHaveURL((url) => !url.searchParams.has('recipe'));
      await page.goto('/saved');
      await ready(page);
      await expect(page.getByText('Своїх рецептів ще немає.')).toBeVisible();
      await expect(page.getByRole('link', { name })).toHaveCount(0);
    });

    test('errors, a failed and a slow save, a double press', async ({ page }) => {
      page.setDefaultTimeout(10000);
      await register(page);
      await openForm(page);
      const name = `Пиріг ${width} ${Date.now()}`;

      await field(page, 'Інгредієнт 1: кількість').fill('трохи');
      await field(page, 'Крок 1').fill('а'.repeat(2001));
      await save(page).click();
      await expect(nameField(page)).toBeFocused();
      await expect(nameField(page)).toHaveAccessibleDescription('Напиши назву рецепта.');
      await expect(page.getByRole('alert')).toHaveCount(1);
      await expect(page.getByRole('alert')).toContainText('помилок: 4');
      await expect(ingredient(page, 1)).toHaveAttribute('aria-invalid', 'true');
      await expect(field(page, 'Крок 1')).toHaveAccessibleDescription(/Крок задовгий: не більше 2000 знаків/);
      await expect(field(page, 'Крок 1')).toHaveValue('а'.repeat(2001));
      await expectUiRules(page);
      await page.screenshot({ path: test.info().outputPath('errors.png'), fullPage: true });

      await nameField(page).fill(name);
      await ingredient(page, 1).fill('Яблука');
      await field(page, 'Інгредієнт 1: кількість').fill('1/2');
      await field(page, 'Крок 1').fill('Спечи.');

      run('ALTER TABLE OwnRecipes RENAME TO OwnRecipesAway');
      try {
        await save(page).click();
        await expect(page.getByRole('alert')).toContainText('Набране лишилося на місці');
        await expect(nameField(page)).toHaveValue(name);
        await expect(field(page, 'Крок 1')).toHaveValue('Спечи.');
      } finally {
        run('ALTER TABLE OwnRecipesAway RENAME TO OwnRecipes');
      }

      // Another writer holds the database for a while.
      const lock = open();
      lock.exec('BEGIN IMMEDIATE');
      try {
        await save(page).dblclick();
        await page.waitForTimeout(1500);
        // It reads "Зберігаю…" by now.
        await page.locator('.ui-form .ui-btn-lime').click({ force: true });
      } finally {
        lock.exec('COMMIT');
        lock.close();
      }

      await expect(page.getByRole('dialog', { name })).toBeVisible();
      const db = open();
      expect(db.prepare('SELECT COUNT(*) AS n FROM OwnRecipes WHERE Name = ?').get(name).n).toBe(1);
      db.close();
    });
  });
}

test('leaving asks only when something is typed, and a reload keeps the text', async ({ page }) => {
  page.setDefaultTimeout(10000);
  await register(page);
  await openForm(page);
  const native = [];
  page.on('dialog', (dialog) => {
    native.push(dialog.type());
    return dialog.accept();
  });
  const question = page.getByRole('alertdialog');
  const recipes = page.getByRole('link', { name: 'Рецепти', exact: true }).filter({ visible: true });

  await recipes.click();
  await expect(page).toHaveURL((url) => url.pathname === '/');
  expect(native).toEqual([]);

  await openForm(page);
  await nameField(page).fill('Чернетка');
  await field(page, 'Крок 1').fill('Довгий крок. '.repeat(100));
  await field(page, 'Порції').click();
  await recipes.click();
  await question.getByRole('button', { name: 'Залишитися' }).click();
  await expect(question).toHaveCount(0);
  expect(native).toEqual([]);
  await expect(page).toHaveURL(/recipes\/new/);
  await expect(nameField(page)).toHaveValue('Чернетка');

  // Reload: the browser is told to ask (Playwright's Firefox shows no such dialog), and the text comes back.
  expect(await page.evaluate(() => !window.dispatchEvent(new Event('beforeunload', { cancelable: true })))).toBe(true);
  await page.reload();
  await expect(nameField(page)).toBeEnabled();
  await expect(nameField(page)).toHaveValue('Чернетка');
  await expect(field(page, 'Крок 1')).toHaveValue('Довгий крок. '.repeat(100));
  await expect(page.getByText('Повернули те, що було набрано раніше.')).toBeVisible();

  // Leaving for good forgets it.
  await recipes.click();
  await question.getByRole('button', { name: 'Покинути' }).click();
  await expect(page).toHaveURL((url) => url.pathname === '/');
  await openForm(page);
  await expect(nameField(page)).toHaveValue('');
});

test('a guest signs in and comes back, and a failed list of own recipes says so', async ({ page }) => {
  page.setDefaultTimeout(10000);
  await page.goto('/recipes/new');
  await expect(page).toHaveURL(/\/login\?ReturnUrl=%2Frecipes%2Fnew/);
  const form = page.locator('form[action="/account/register"]');
  await form.getByLabel('Email').fill(`e2e-own-${Date.now()}@example.com`);
  await form.getByLabel('Пароль').fill('Test-password-1');
  await form.getByRole('button', { name: 'Зареєструватися' }).click();
  await expect(page).toHaveURL(/\/recipes\/new$/);

  run('ALTER TABLE OwnRecipes RENAME TO OwnRecipesAway');
  try {
    await page.goto('/saved');
    await expect(page.getByRole('alert')).toHaveText('Не вдалося завантажити твої рецепти.');
    await expect(page.getByText('Тут поки порожньо.')).toBeVisible();
  } finally {
    run('ALTER TABLE OwnRecipesAway RENAME TO OwnRecipes');
  }
});

const draft = (page) => page.evaluate(() => {
  const key = Object.keys(sessionStorage).find((name) => name.startsWith('own-recipe:'));
  return key ? JSON.parse(sessionStorage.getItem(key)) : null;
});
const rows = (page) => page.getByRole('group', { name: /^Інгредієнт \d/ });
const count = (name) => {
  const db = open();
  try {
    return db.prepare('SELECT COUNT(*) AS n FROM OwnRecipes WHERE Name = ?').get(name).n;
  } finally {
    db.close();
  }
};

// Another writer: a save waits until it lets go.
async function whileLocked(action) {
  const lock = open();
  lock.exec('BEGIN IMMEDIATE');
  try {
    await action();
  } finally {
    lock.exec('COMMIT');
    lock.close();
  }
}

// A double click as a person makes it: the page has redrawn before the second press lands on the same spot.
async function slowDoubleClick(page, button, redrawn) {
  await button.scrollIntoViewIfNeeded();
  const box = await button.boundingBox();
  await page.mouse.move(box.x + box.width / 2, box.y + box.height / 2);
  await page.mouse.down();
  await page.mouse.up();
  await redrawn();
  await page.mouse.down({ clickCount: 2 });
  await page.mouse.up({ clickCount: 2 });
  await page.waitForTimeout(300);
}

// Serves the form's module with another clearDraft. The list says whether that was done: it must not be empty.
async function replaceClearDraft(page, code) {
  const patched = [];
  // The served name carries a fingerprint: RecipeForm.<hash>.razor.js.
  await page.route(/\/Components\/RecipeForm[^/]*\.js/, async (route) => {
    const response = await route.fetch();
    const original = await response.text();
    const body = original.replace('export function clearDraft(key) {', code);
    if (body !== original) patched.push(route.request().url());
    await route.fulfill({ response, body });
  });
  return patched;
}

async function newForm(page) {
  page.setDefaultTimeout(10000);
  await register(page);
  await openForm(page);
}

test('a reload keeps the text of a field that was not left', async ({ page }) => {
  await newForm(page);
  page.on('dialog', (dialog) => dialog.accept());
  await field(page, 'Крок 1').click();
  await page.keyboard.type('Не виходячи з поля');
  await expect.poll(async () => (await draft(page))?.Steps[0].Text).toBe('Не виходячи з поля');
  await expect(field(page, 'Крок 1')).toBeFocused();

  await page.reload();
  await expect(field(page, 'Крок 1')).toHaveValue('Не виходячи з поля');
});

// The same text sent twice is one recipe; a changed one is a second recipe, and the first stays as it was.
for (const edited of [false, true]) {
  test(`a reload during a save and a second save${edited ? ' after an edit' : ''}`, async ({ page }) => {
    await newForm(page);
    page.on('dialog', (dialog) => dialog.accept());
    const name = `Двічі ${edited} ${Date.now()}`;
    const second = edited ? `${name} змінений` : name;
    await nameField(page).fill(name);

    await whileLocked(async () => {
      await save(page).click();
      await expect(page.getByRole('button', { name: 'Зберігаю…' })).toBeVisible();
      await page.reload();
      await expect(nameField(page)).toHaveValue(name);
      await nameField(page).fill(second);
      await save(page).click();
      await expect(page.getByRole('button', { name: 'Зберігаю…' })).toBeVisible();
    });

    await expect(page.getByRole('dialog', { name: second })).toBeVisible();
    // The save of the closed page may end after that of the new one.
    await page.waitForTimeout(1000);
    expect([count(name), count(second)]).toEqual([1, 1]);
  });
}

test('two different recipes from a duplicated tab are two recipes', async ({ page }) => {
  await newForm(page);
  const name = `Вкладка ${Date.now()}`;
  await nameField(page).fill(name);
  await expect.poll(async () => (await draft(page))?.Name).toBe(name);

  // window.open copies sessionStorage, as "duplicate tab" does: both forms send one submission id.
  const [copy] = await Promise.all([page.waitForEvent('popup'), page.evaluate(() => { window.open('/recipes/new'); })]);
  await expect(nameField(copy)).toHaveValue(name);
  expect((await draft(copy)).SubmissionId).toBe((await draft(page)).SubmissionId);

  await save(page).click();
  await expect(page.getByRole('dialog', { name })).toBeVisible();
  await nameField(copy).fill(`${name} другий`);
  await save(copy).click();
  await expect(copy.getByRole('dialog', { name: `${name} другий` })).toBeVisible();
  expect([count(name), count(`${name} другий`)]).toEqual([1, 1]);
});

test('an old draft gets an id before the first write, and an emptied form a new one', async ({ page }) => {
  await newForm(page);
  await nameField(page).fill('Перший');
  await expect.poll(async () => (await draft(page))?.Name).toBe('Перший');
  const first = (await draft(page)).SubmissionId;
  await nameField(page).fill('');
  await nameField(page).fill('Другий');
  await expect.poll(async () => (await draft(page))?.Name).toBe('Другий');
  expect((await draft(page)).SubmissionId).not.toBe(first);

  for (const id of [undefined, 'не guid']) {
    page.once('dialog', (dialog) => dialog.accept());
    await page.evaluate((value) => {
      const key = Object.keys(sessionStorage).find((name) => name.startsWith('own-recipe:'));
      // Stored as the page is left, so that nothing of the page writes over it.
      addEventListener('pagehide', () => sessionStorage.setItem(key, JSON.stringify({ Name: 'Старий', SubmissionId: value, Ingredients: [], Steps: [] })));
    }, id);
    await page.reload();
    await expect(nameField(page)).toHaveValue('Старий');
    if (id === undefined) continue;
    await whileLocked(async () => {
      await save(page).click();
      await expect.poll(async () => (await draft(page)).SubmissionId).toMatch(/^[0-9a-f]{32}$/);
    });
  }

  await expect(page.getByRole('dialog', { name: 'Старий' })).toBeVisible();
});

test('the fields wait for a slow save and come back after a failed one', async ({ page }) => {
  await newForm(page);
  await nameField(page).fill(`Повільно ${Date.now()}`);
  const busy = page.getByRole('button', { name: 'Зберігаю…' });

  run('ALTER TABLE OwnRecipes RENAME TO OwnRecipesAway');
  try {
    await save(page).click();
    await expect(page.getByRole('alert')).toContainText('Не вдалося зберегти');
    await expect(nameField(page)).toBeEnabled();
  } finally {
    run('ALTER TABLE OwnRecipesAway RENAME TO OwnRecipes');
  }

  await whileLocked(async () => {
    await save(page).click();
    await expect(busy).toHaveAttribute('aria-disabled', 'true');
    await expect(busy).toHaveCSS('opacity', '0.5');
    await expect(nameField(page)).toBeDisabled();
    await expect(field(page, 'Крок 1')).toBeDisabled();
    await expect(page.getByRole('button', { name: 'Додати крок' })).toBeDisabled();
    // The button is not disabled: the keyboard focus stays on it.
    await expect(busy).toHaveJSProperty('disabled', false);
    await expect(busy).toBeFocused();
  });
  await expect(page.getByRole('dialog')).toContainText('Рецепт збережено');
});

// A real copy and paste into the focused field: only Chromium lets a test write the clipboard itself.
async function paste(page, text) {
  const target = await page.evaluateHandle(() => document.activeElement);
  await page.evaluate((value) => {
    const source = document.createElement('textarea');
    source.id = 'copy-source';
    source.value = value;
    document.body.append(source);
    source.select();
  }, text);
  await page.keyboard.press('ControlOrMeta+C');
  await target.evaluate((field) => {
    document.getElementById('copy-source').remove();
    field.focus();
    field.select();
  });
  await page.keyboard.press('ControlOrMeta+V');
}

test('a long step is not lost, and a paste too big for a field is refused', async ({ page }) => {
  await newForm(page);
  const name = `Довгий ${Date.now()}`;
  const long = 'я'.repeat(10000);
  await nameField(page).fill(name);
  await field(page, 'Крок 1').fill(long);
  await save(page).click();
  await expect(field(page, 'Крок 1')).toHaveAccessibleDescription(/Крок задовгий/);
  await expect(field(page, 'Крок 1')).toHaveValue(long);
  expect(count(name)).toBe(0);

  await field(page, 'Автор').fill('Галя');
  // 40 000 characters; then 14 000 control characters, under the limit of characters but 168 KB as sent.
  for (const text of ['б'.repeat(40000), '\u0001'.repeat(14000)]) {
    await field(page, 'Автор').focus();
    await paste(page, text);
    await expect(field(page, 'Автор')).toHaveAccessibleDescription(/Текст задовгий: .* Нічого не вставлено/);
    await expect(field(page, 'Автор')).toHaveValue('Галя');
    // The next change takes the message away.
    await field(page, 'Порції').fill(text.length > 20000 ? '2' : '3');
    await expect(field(page, 'Автор')).not.toHaveAttribute('aria-invalid', /.*/);
  }

  await field(page, 'Крок 1').fill('Звари.');
  await save(page).click();
  await expect(page.getByRole('dialog', { name })).toContainText('Звари.');
  await expect(page.getByRole('dialog', { name })).toContainText('Галя');
});

test('a double click removes one row and one step', async ({ page }) => {
  await newForm(page);
  await page.getByRole('textbox', { name: /^Вставити списком/ }).fill('Сіль\nЦукор\nПерець');
  await page.getByRole('button', { name: 'Додати з тексту' }).click();
  await expect(rows(page)).toHaveCount(3);
  await slowDoubleClick(page, page.getByRole('button', { name: 'Інгредієнт 1: прибрати' }), () => expect(rows(page)).toHaveCount(2));
  await expect(rows(page)).toHaveCount(2);

  await field(page, 'Крок 1').fill('Раз');
  for (const [n, text] of [[2, 'Два'], [3, 'Три']]) {
    await page.getByRole('button', { name: 'Додати крок' }).click();
    await field(page, `Крок ${n}`).fill(text);
  }
  const steps = page.getByRole('textbox', { name: /^Крок \d/ });
  await slowDoubleClick(page, page.getByRole('button', { name: 'Крок 1: прибрати' }), () => expect(steps).toHaveCount(2));
  await expect(steps).toHaveCount(2);

  // A keyboard press still works.
  await page.getByRole('button', { name: 'Крок 1: прибрати' }).press('Enter');
  await expect(page.getByRole('textbox', { name: /^Крок \d/ })).toHaveCount(1);
});

test('a corrected field loses its error at once, and no new error appears', async ({ page }) => {
  await newForm(page);
  await ingredient(page, 1).fill('Кріп');
  await page.getByRole('combobox', { name: 'Інгредієнт 1: одиниця' }).selectOption('інша');
  await save(page).click();
  const other = field(page, 'Інгредієнт 1: своя одиниця');
  await expect(page.getByRole('alert')).toContainText('помилок: 2');
  await expect(other).toHaveAttribute('aria-invalid', /.*/);
  await expect(other).toHaveAccessibleDescription('Напиши свою одиницю або вибери іншу зі списку.');

  await nameField(page).fill('Суп');
  await expect(nameField(page)).not.toHaveAttribute('aria-invalid', /.*/);
  await expect(page.getByRole('alert')).toContainText('помилок: 1. Напиши свою одиницю');
  await field(page, 'Порції').fill('0');
  await other.fill('пучок');
  await expect(other).not.toHaveAttribute('aria-invalid', /.*/);
  await expect(page.getByRole('alert')).toHaveCount(0);
  await expect(field(page, 'Порції')).not.toHaveAttribute('aria-invalid', /.*/);
});

test('a saved or left recipe leaves no draft, even when typed just before', async ({ page }) => {
  // A clearing that takes longer than the pause before a store.
  const patched = await replaceClearDraft(page,
    'export async function clearDraft(key) { sessionStorage.removeItem(key); await new Promise(done => setTimeout(done, 600)); return;');
  await newForm(page);
  await nameField(page).pressSequentially('Швидко');
  await save(page).click();
  await expect(page.getByRole('dialog', { name: 'Швидко' })).toBeVisible();
  await page.waitForTimeout(500);
  expect(await draft(page)).toBeNull();

  await openForm(page);
  await nameField(page).pressSequentially('Йду');
  // Like the browser's "back": the field keeps the focus, so its store still waits for its turn.
  await page.evaluate(() => Blazor.navigateTo('/'));
  await page.getByRole('alertdialog').getByRole('button', { name: 'Покинути' }).click();
  await expect(page).toHaveURL((url) => url.pathname === '/');
  await page.waitForTimeout(500);
  expect(await draft(page)).toBeNull();
  expect(patched).not.toEqual([]);
});

test('a draft that cannot be cleared does not keep the person on the form', async ({ page }) => {
  const patched = await replaceClearDraft(page, 'export function clearDraft(key) { throw new Error("full");');
  await newForm(page);
  await nameField(page).fill('Попри все');
  await save(page).click();
  await expect(page.getByRole('dialog', { name: 'Попри все' })).toBeVisible();
  expect(patched).not.toEqual([]);
});

test('a failed delete of a long recipe says so next to the button, once', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 640 });
  await newForm(page);
  await nameField(page).fill('Дуже довгий рецепт');
  await page.getByRole('textbox', { name: /^Вставити списком/ }).fill(Array.from({ length: 60 }, (_, i) => `Продукт ${i} - 1 кг`).join('\n'));
  await page.getByRole('button', { name: 'Додати з тексту' }).click();
  await save(page).click();
  const panel = page.getByRole('dialog', { name: 'Дуже довгий рецепт' });
  const remove = panel.getByRole('button', { name: 'Видалити рецепт' });
  await remove.scrollIntoViewIfNeeded();

  run('ALTER TABLE OwnRecipes RENAME TO OwnRecipesAway');
  try {
    await remove.click();
    await pastRepeat(page);
    await panel.getByRole('alertdialog').getByRole('button', { name: 'Видалити', exact: true }).click();
    const error = page.getByRole('alert');
    await expect(error).toHaveText('Не вдалося видалити рецепт. Спробуй ще раз.');
    await expect(error).toHaveCount(1);
    await expect(error).toBeInViewport({ ratio: 1 });
    await expect(remove).toBeFocused();
  } finally {
    run('ALTER TABLE OwnRecipesAway RENAME TO OwnRecipes');
  }
});

test('the fields lock at the press on a slow line, and open again after each failure', async ({ page }) => {
  await newForm(page);
  // What the server says arrives late; what the browser says does not.
  await page.routeWebSocket(/_blazor/, (socket) => {
    const server = socket.connectToServer();
    socket.onMessage((message) => server.send(message));
    server.onMessage((message) => setTimeout(() => socket.send(message), 500));
  });
  // A new page, so that its connection goes through the delay.
  await page.goto('/recipes/new');
  await expect(nameField(page)).toBeEnabled({ timeout: 15000 });
  const press = async () => {
    await save(page).click();
    // At once, long before the server can answer.
    expect(await nameField(page).isDisabled()).toBe(true);
    expect(await field(page, 'Крок 1').isDisabled()).toBe(true);
  };

  // A failed check, twice: nothing of the form's state changes the second time.
  for (let attempt = 0; attempt < 2; attempt++) {
    await field(page, 'Порції').click();
    await press();
    await expect(nameField(page)).toBeEnabled();
    await expect(nameField(page)).toBeFocused();
  }

  await nameField(page).fill(`Повільна мережа ${Date.now()}`);
  run('ALTER TABLE OwnRecipes RENAME TO OwnRecipesAway');
  try {
    for (let attempt = 0; attempt < 2; attempt++) {
      await press();
      await expect(page.getByRole('alert')).toContainText('Не вдалося зберегти');
      await expect(nameField(page)).toBeEnabled();
    }
  } finally {
    run('ALTER TABLE OwnRecipesAway RENAME TO OwnRecipes');
  }

  await press();
  await expect(page.getByRole('dialog')).toContainText('Рецепт збережено', { timeout: 15000 });
});

test('a second press before the fields are open again loses nothing', async ({ page }) => {
  await newForm(page);
  let delay = 0;
  await page.routeWebSocket(/_blazor/, (socket) => {
    const server = socket.connectToServer();
    socket.onMessage((message) => server.send(message));
    server.onMessage((message) => setTimeout(() => socket.send(message), delay));
  });
  await page.goto('/recipes/new');
  await expect(nameField(page)).toBeEnabled({ timeout: 15000 });
  const before = `Перед ${Date.now()}`;
  const after = `${before} і після`;
  await nameField(page).fill(before);
  // From now on what the server says is late.
  delay = 1500;

  run('ALTER TABLE OwnRecipes RENAME TO OwnRecipesAway');
  try {
    await save(page).click();
    // One round trip (the draft is stored first), then the failure: the server's word about it is on the way.
    await page.waitForTimeout(2000);
  } finally {
    run('ALTER TABLE OwnRecipesAway RENAME TO OwnRecipes');
  }

  // A second press before the fields open, and typing as soon as they do.
  await page.locator('.ui-form .ui-btn-lime').click({ force: true });
  await expect(nameField(page)).toBeEnabled();
  await nameField(page).fill(after);
  // Long enough for a second save, had the server started one.
  await page.waitForTimeout(4000);

  // No second save took the old text: what was typed stays in the field.
  expect([count(before), count(after)]).toEqual([0, 0]);
  await expect(nameField(page)).toHaveValue(after);
  // And the form works.
  await expect(nameField(page)).toBeEnabled();
  await save(page).click();
  await expect(page.getByRole('dialog', { name: after })).toBeVisible({ timeout: 15000 });
  expect([count(before), count(after)]).toEqual([0, 1]);
});
