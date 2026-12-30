const { test, expect } = require('@playwright/test');
const os = require('os');
const path = require('path');
const { DatabaseSync } = require('node:sqlite');
const { register } = require('./account');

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

      let question = '';
      page.once('dialog', (dialog) => { question = dialog.message(); dialog.dismiss(); });
      await panel.getByRole('button', { name: 'Видалити рецепт' }).click();
      await expect.poll(() => question).toContain('із плану, календаря та збережених');
      await expect(panel).toBeVisible();
      page.once('dialog', (dialog) => dialog.accept());
      await panel.getByRole('button', { name: 'Видалити рецепт' }).click();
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
        await save(page).click();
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
  const asked = [];
  let answer = false;
  page.on('dialog', (dialog) => {
    asked.push(dialog.type());
    return answer ? dialog.accept() : dialog.dismiss();
  });
  const recipes = page.getByRole('link', { name: 'Рецепти', exact: true }).filter({ visible: true });

  await recipes.click();
  await expect(page).toHaveURL((url) => url.pathname === '/');
  expect(asked).toEqual([]);

  await openForm(page);
  await nameField(page).fill('Чернетка');
  await field(page, 'Крок 1').fill('Довгий крок. '.repeat(100));
  await field(page, 'Порції').click();
  await recipes.click();
  await expect.poll(() => asked).toEqual(['confirm']);
  await expect(page).toHaveURL(/recipes\/new/);
  await expect(nameField(page)).toHaveValue('Чернетка');

  // Reload: the browser asks, and the text comes back.
  answer = true;
  await page.reload();
  await expect.poll(() => asked).toEqual(['confirm', 'beforeunload']);
  await expect(nameField(page)).toBeEnabled();
  await expect(nameField(page)).toHaveValue('Чернетка');
  await expect(field(page, 'Крок 1')).toHaveValue('Довгий крок. '.repeat(100));
  await expect(page.getByText('Повернули те, що було набрано раніше.')).toBeVisible();

  // Leaving for good forgets it.
  await recipes.click();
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
