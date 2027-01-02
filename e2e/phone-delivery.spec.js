const { test, expect } = require('@playwright/test');
const { register } = require('./account');

test.skip(process.env.SILPO_API_STUB !== 'true', 'The cart flow writes to a real cart; it only runs on the stub');

const field = (page) => page.getByRole('combobox', { name: 'Адреса з номером будинку' });
const confirm = (page) => page.getByRole('button', { name: 'Підтвердити час' });
const another = (page) => page.getByRole('button', { name: 'Інша адреса' });
const choose = (page) => page.getByRole('button', { name: 'Обрати', exact: true });
const chosen = (page, text) => page.locator('.ui-silpo strong[tabindex="-1"]').filter({ hasText: text });
const focusOnBody = (page) => page.evaluate(() => document.activeElement === document.body);

// Wholly on screen and above the tab bar, which covers the bottom of the window.
async function expectClear(page, locator) {
  await expect(locator).toBeInViewport({ ratio: 1 });
  const bar = await page.locator('.ui-tabbar').boundingBox();
  await expect.poll(async () => { const box = await locator.boundingBox(); return box.y + box.height; }).toBeLessThanOrEqual(bar.y);
}

async function openEditor(page, width = 390) {
  page.setDefaultTimeout(10000);
  await page.setViewportSize({ width, height: 664 });
  await register(page);
  await page.getByTestId('recipe-card').filter({ hasText: 'Плов' }).getByRole('button', { name: 'Додати: Плов' }).click();
  await expect(page.getByTestId('plan-bar')).toBeVisible();
  await page.goto('/silpo');
  await page.getByRole('link', { name: 'Увійти в Сільпо' }).click();
  await field(page).waitFor();
}

async function pickAddress(page, text = 'Київ, Тестова, 1') {
  await field(page).fill(text);
  await page.getByRole('button', { name: 'Знайти' }).click();
  await choose(page).click();
  await expect(chosen(page, 'Тестова')).toBeFocused();
}

for (const width of [390, 320]) {
  test(`the confirm button comes into view by itself at ${width}`, async ({ page }) => {
    await openEditor(page, width);
    await pickAddress(page);
    await expect(field(page)).toHaveCount(0);
    await expect(choose(page)).toHaveCount(0);
    await expectClear(page, page.getByRole('button', { name: 'Самовивіз' }));

    const home = page.getByRole('button', { name: 'Доставка додому' });
    await home.click();
    await expectClear(page, confirm(page));
    await expect(home).toBeFocused();
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width);
  });
}

test('another address brings the search back with the text and the focus', async ({ page }) => {
  await openEditor(page);
  await pickAddress(page);
  await page.getByRole('button', { name: 'Доставка додому' }).click();
  await another(page).click();
  await expect(field(page)).toBeFocused();
  await expect(field(page)).toHaveValue('Київ, Тестова, 1');
  await expect(confirm(page)).toHaveCount(0);
  await expect(another(page)).toHaveCount(0);

  await choose(page).click();
  await expect(chosen(page, 'Тестова')).toBeFocused();
  await page.getByRole('button', { name: 'Доставка додому' }).click();
  await confirm(page).click();
  await expect(page.getByTestId('silpo-delivery')).toContainText('вулиця Тестова');

  // Changing a saved delivery starts with the search again, and can be cancelled.
  await page.getByRole('button', { name: 'Змінити' }).click();
  await pickAddress(page);
  await expect(page.getByRole('heading', { name: 'Інший час' })).toHaveCount(0);
  await another(page).click();
  await expect(page.getByRole('heading', { name: 'Інший час' })).toBeVisible();
  await page.getByRole('button', { name: 'Скасувати' }).click();
  await expect(page.getByTestId('silpo-delivery')).toContainText('вулиця Тестова');
});

test('self pickup shows the stores, then the times, without scrolling by hand', async ({ page }) => {
  await openEditor(page);
  await pickAddress(page);
  await page.getByRole('button', { name: 'Самовивіз' }).click();
  const store = page.getByRole('button', { name: 'Обрати магазин' });
  await expectClear(page, store);
  await store.click();
  await expectClear(page, confirm(page));
  await expect(store).toBeFocused();
  await confirm(page).click();
  await expect(page.getByTestId('silpo-delivery')).toContainText('Самовивіз');
});

test('a store from the suggestions keeps the focus on the page', async ({ page }) => {
  await openEditor(page);
  await field(page).fill('Нава');
  await page.getByRole('option', { name: 'Наварія, вулиця Вигадана, 3', exact: true }).click();
  await expect(chosen(page, 'Вигадана')).toBeFocused();
  await expectClear(page, confirm(page));
  expect(await focusOnBody(page)).toBe(false);
  await another(page).click();
  await expect(field(page)).toBeFocused();
  await expect(field(page)).toHaveValue('Наварія, вулиця Вигадана, 3');
});

test('stores of the previous address are not offered when the new lookup fails', async ({ page }) => {
  await openEditor(page);
  await pickAddress(page);
  await page.getByRole('button', { name: 'Самовивіз' }).click();
  const store = page.getByRole('button', { name: 'Обрати магазин' });
  await expect(store).toBeVisible();

  await another(page).click();
  await pickAddress(page, 'Тестова, 1 збій магазинів');
  await page.getByRole('button', { name: 'Самовивіз' }).click();
  await expect(page.getByTestId('silpo-message')).toContainText('Не вдалося');
  await expect(store).toHaveCount(0);
});

for (const [name, words] of [['options', 'повільно'], ['failure', 'повільно збій способів']]) {
  test(`${name} for an address corrected meanwhile are dropped`, async ({ page }) => {
    await openEditor(page);
    await field(page).fill(`Київ, Тестова, 1 ${words}`);
    await page.getByRole('button', { name: 'Знайти' }).click();
    await choose(page).click();
    const busy = page.getByTestId('silpo-message').filter({ hasText: 'Перевіряю' });
    await expect(busy).toBeVisible();
    await field(page).fill('Київ, Тестова, 12');
    await expect(busy).toHaveCount(0);

    await expect(field(page)).toHaveValue('Київ, Тестова, 12');
    await expect(field(page)).toBeFocused();
    await expect(chosen(page, 'Тестова')).toHaveCount(0);
    await expect(page.getByRole('button', { name: 'Доставка додому' })).toHaveCount(0);
    await expect(page.getByTestId('silpo-message')).toHaveCount(0);
  });
}
