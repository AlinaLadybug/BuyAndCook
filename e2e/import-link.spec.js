const { test, expect } = require('@playwright/test');
const { register, activate } = require('./account');

// Invented pages of StubRecipePageSource (RecipeImport__UseStub): nothing is fetched from the internet.
const site = 'https://recipes.example';
const ready = (page) => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
const link = (page) => page.getByLabel('Посилання на рецепт');
const button = (page) => page.getByRole('button', { name: /^(Заповнити з посилання|Завантажую…)$/ });
const name = (page) => page.getByLabel('Назва рецепта');
const filled = (page) => page.locator('#f-imported');
const imported = 'Вигаданий борщ із тестів';

async function open(page) {
  page.setDefaultTimeout(10000);
  await register(page);
  await page.goto('/recipes/new');
  await expect(button(page)).toBeEnabled();
}

async function load(page, path) {
  await link(page).fill(site + path);
  await activate(button(page));
}

test('a link fills the form, which is saved only by the person', async ({ page }) => {
  await open(page);
  await load(page, '/old-borshch');

  await expect(filled(page)).toBeFocused();
  await expect(filled(page)).toContainText('Кількість не розпізнано: 1.');
  await expect(name(page)).toHaveValue(imported);
  await expect(page.getByLabel('Інгредієнт 1: назва')).toHaveValue('Олії');
  await expect(page.getByLabel('Інгредієнт 1: кількість')).toHaveValue('2');
  await expect(page.getByLabel('Інгредієнт 1: одиниця')).toHaveValue('ст. л.');
  await expect(page.getByLabel('Інгредієнт 3: назва')).toHaveValue('трохи вигаданої зелені на око 2');
  await expect(page.getByLabel('Крок 2', { exact: true })).toHaveValue('Звари борщ.');
  await expect(page.getByLabel('Порції')).toHaveValue('4');
  await expect(page.getByLabel('Час: години')).toHaveValue('1');
  await expect(page.getByLabel('Час: хвилини')).toHaveValue('30');
  await expect(page.getByLabel('Автор')).toHaveValue('Тестовий Кухар');
  await expect(page.getByLabel('Посилання на джерело')).toHaveValue(`${site}/borshch`);

  // A reload keeps the import, and nothing was saved by it.
  page.on('dialog', (dialog) => dialog.accept());
  await page.reload();
  await expect(name(page)).toHaveValue(imported);
  await expect(filled(page)).toBeVisible();
  await expect(link(page)).toHaveValue(`${site}/old-borshch`);
  await page.goto('/saved');
  await ready(page);
  await expect(page.getByRole('link', { name: imported })).toHaveCount(0);

  await page.goto('/recipes/new');
  await expect(name(page)).toHaveValue(imported);
  await activate(page.getByRole('button', { name: 'Зберегти рецепт' }));
  await expect(page.getByRole('dialog', { name: imported })).toContainText('Звари борщ.');
});

test('typed text is replaced only after a yes, also text typed while the page loads', async ({ page }) => {
  await open(page);
  await link(page).fill(`${site}/slow`);
  await activate(button(page));
  await expect(button(page)).toHaveText('Завантажую…');
  await expect(button(page)).toBeFocused();
  await button(page).press('Enter'); // a second press does nothing; click() would wait for the button
  await name(page).fill('Моя назва');

  const asked = [];
  page.once('dialog', (dialog) => { asked.push(dialog.message()); dialog.dismiss(); });
  await expect(button(page)).toHaveText('Заповнити з посилання');
  expect(asked).toEqual(['Замінити набране у формі даними зі сторінки?']);
  await expect(name(page)).toHaveValue('Моя назва');
  await expect(filled(page)).toHaveCount(0);
  // The fields are open again.
  await name(page).fill('Моя інша назва');
  await expect(name(page)).toHaveValue('Моя інша назва');

  page.once('dialog', (dialog) => dialog.accept());
  await load(page, '/borshch');
  await expect(name(page)).toHaveValue(imported);
  await expect(filled(page)).toBeFocused();
  await name(page).fill('Після імпорту');
  await expect(name(page)).toHaveValue('Після імпорту');
});

test('every failure says why next to the button and leaves the form', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 568 });
  await open(page);
  await name(page).fill('Моя назва');
  const alert = page.getByRole('alert');
  for (const [path, text] of [
    ['/error/Robots', 'Сайт не дозволяє читати цю сторінку.'],
    ['/error/Timeout', 'Сайт не відповів вчасно.'],
    ['/no-recipe', 'На цій сторінці немає даних рецепта.'],
    ['/nothing', 'Такої сторінки немає. Перевір посилання.'],
  ]) {
    await load(page, path);
    await expect(alert).toHaveCount(1);
    await expect(alert).toContainText(`${text} Додай рецепт вручну нижче.`);
    await expect(alert).toBeInViewport({ ratio: 1 });
    await expect(name(page)).toHaveValue('Моя назва');
  }

  // Enter in the field imports too; the error goes with the next change of the link.
  await link(page).fill('recipes.example/borshch');
  await link(page).press('Enter');
  await expect(alert).toContainText('Це не схоже на посилання');
  await link(page).fill(site);
  await expect(alert).toHaveCount(0);
});

test('what a long page lost is said, and the limits of the form hold', async ({ page }) => {
  await open(page);
  await load(page, '/long');

  await expect(filled(page)).toBeFocused();
  for (const text of ['Назву рецепта скорочено.', 'Взято лише перші 100 інгредієнтів', 'Деякі кроки скорочено',
    'Взято лише перші 60 кроків', 'не вдалося прочитати']) {
    await expect(filled(page)).toContainText(text);
  }
  await expect(page.getByLabel('Інгредієнт 100: назва')).toHaveValue('Складник 100');
  await expect(page.getByLabel('Інгредієнт 101: назва')).toHaveCount(0);
});

test('saving or leaving while the page loads cancels the import', async ({ page }) => {
  await open(page);
  await link(page).fill(`${site}/slow`);
  await activate(button(page));
  await expect(button(page)).toHaveText('Завантажую…');
  await activate(page.getByRole('button', { name: 'Зберегти рецепт' }));
  await expect(page.getByText('Завантаження за посиланням скасовано.')).toBeVisible();
  await expect(button(page)).toHaveText('Заповнити з посилання');

  await activate(button(page));
  await expect(button(page)).toHaveText('Завантажую…');
  await page.getByRole('navigation', { name: 'Розділи' }).getByRole('link', { name: 'Збережені' }).click();
  await expect(page).toHaveURL(/\/saved$/);
  // Longer than the slow page takes: nothing of it arrives afterwards.
  await page.waitForTimeout(3500);
  await page.goto('/recipes/new');
  await expect(button(page)).toBeEnabled();
  await expect(name(page)).toHaveValue('');
});
