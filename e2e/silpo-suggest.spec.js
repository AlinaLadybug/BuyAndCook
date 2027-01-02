const { test, expect } = require('@playwright/test');
const { register, tabKey } = require('./account');

test.skip(process.env.SILPO_API_STUB !== 'true', 'The cart flow writes to a real cart; it only runs on the stub');

const field = (page) => page.getByRole('combobox', { name: 'Адреса з номером будинку' });
const list = (page) => page.getByRole('listbox');
const option = (page, name) => page.getByRole('option', { name, exact: true });
const stores = (page) => page.getByRole('group', { name: 'Магазини Сільпо, самовивіз' });
const places = (page) => page.getByRole('group', { name: 'Адреси доставки' });
const STORE = 'Наварія, вулиця Вигадана, 3';
const STREET = 'Наварія, вулиця Зразкова';

async function openEditor(page, width = 390, height = 720) {
  page.setDefaultTimeout(10000);
  await page.setViewportSize({ width, height });
  await register(page);
  await page.getByTestId('recipe-card').filter({ hasText: 'Плов' }).getByRole('button', { name: 'Додати: Плов' }).click();
  await expect(page.getByTestId('plan-bar')).toBeVisible();
  await page.goto('/silpo');
  await page.getByRole('link', { name: 'Увійти в Сільпо' }).click();
  await field(page).waitFor();
}

test('typing suggests stores and addresses, and a store is saved as pickup', async ({ page }) => {
  await openEditor(page);
  await field(page).pressSequentially('Нава', { delay: 50 });
  await expect(stores(page).getByRole('option')).toHaveText([STORE]);
  await expect(places(page).getByRole('option')).toHaveText([STREET]);
  await expect(field(page)).toHaveAttribute('aria-expanded', 'true');
  await expect(page.getByRole('status').filter({ hasText: 'Підказок: 2' })).toHaveCount(1);

  await option(page, STORE).dblclick();
  // The chosen store takes the place of the search.
  await expect(field(page)).toHaveCount(0);
  await expect(page.locator('.ui-silpo strong')).toHaveText(STORE);
  await expect(page.getByRole('button', { name: 'Самовивіз' })).toHaveAttribute('aria-pressed', 'true');
  await expect(page.getByRole('button', { name: 'Доставка додому' })).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Обрати магазин' })).toHaveAttribute('aria-pressed', 'true');
  await page.getByRole('button', { name: 'Підтвердити час' }).click();
  await expect(page.getByTestId('silpo-delivery')).toContainText('Самовивіз');
  await expect(page.getByTestId('silpo-delivery')).toContainText(STORE);
});

test('stores appear while the address answer is still slow', async ({ page }) => {
  await openEditor(page);
  await field(page).fill('Наварія, Вигадана'); // the stub answers these addresses late
  await expect(option(page, STORE)).toBeVisible();
  expect(await places(page).count()).toBe(0);
  await expect(places(page).getByRole('option')).toHaveText([STREET]);
});

test('a street without a house drops the time of the chosen store', async ({ page }) => {
  await openEditor(page);
  const confirm = page.getByRole('button', { name: 'Підтвердити час' });
  const chooseStoreThenStreet = async () => {
    await field(page).fill('Нава');
    await option(page, STORE).click();
    await expect(page.getByRole('button', { name: 'Обрати магазин' })).toBeVisible();
    await expect(confirm).toHaveCount(1);
    // The chosen store takes the place of the search.
    await page.getByRole('button', { name: 'Інша адреса' }).click();
    await field(page).fill('Нава');
    await option(page, STREET).click();
    await expect(page.getByRole('button', { name: 'Обрати магазин' })).toHaveCount(0);
  };

  await chooseStoreThenStreet();
  await expect(confirm).toHaveCount(0);

  // With a ready cart the time picker of that cart comes back with its own times.
  await field(page).fill('Нава');
  await option(page, STORE).click();
  await confirm.click();
  await page.getByRole('button', { name: 'Змінити' }).click();
  await expect(page.getByRole('heading', { name: 'Інший час' })).toBeVisible();
  const times = await page.locator('.ui-silpo select option').allTextContents();
  expect(times.length).toBeGreaterThan(0);
  await chooseStoreThenStreet();
  await expect(page.getByRole('heading', { name: 'Інший час' })).toBeVisible();
  await expect(confirm).toHaveCount(1);
  await expect(page.locator('.ui-silpo select option')).toHaveText(times);
});

test('a street, then a house number, then delivery home', async ({ page }) => {
  await openEditor(page);
  await field(page).fill('Нава');
  await option(page, STREET).click();
  await expect(list(page)).toBeHidden();
  await expect(field(page)).toHaveValue(`${STREET}, `);
  await expect(field(page)).toBeFocused();
  expect(await field(page).evaluate((input) => input.selectionStart)).toBe(`${STREET}, `.length);
  await expect(page.getByText('Допиши номер будинку')).toBeVisible();

  await field(page).pressSequentially('5');
  await expect(page.getByText('Допиши номер будинку')).toHaveCount(0);
  await option(page, `${STREET}, 5`).click();
  await expect(page.locator('.ui-silpo strong')).toHaveText(`${STREET}, 5`);
  await page.getByRole('button', { name: 'Доставка додому' }).click();
  await page.getByRole('button', { name: 'Підтвердити час' }).click();
  await expect(page.getByTestId('silpo-delivery')).toContainText('Доставка додому');
  await expect(page.getByTestId('silpo-delivery')).toContainText(`${STREET}, 5`);
});

test('the keyboard alone moves through the suggestions', async ({ page }) => {
  await openEditor(page);
  await field(page).focus();
  await page.keyboard.type('Нава');
  await expect(option(page, STORE)).toBeVisible();
  await expect(field(page)).not.toHaveAttribute('aria-activedescendant', /./);

  await page.keyboard.press('ArrowDown');
  await expect(option(page, STORE)).toHaveAttribute('aria-selected', 'true');
  await expect(field(page)).toHaveAttribute('aria-activedescendant', await option(page, STORE).getAttribute('id'));
  await page.keyboard.press('ArrowUp');
  await expect(option(page, STREET)).toHaveAttribute('aria-selected', 'true');
  expect(await field(page).evaluate((input) => input.selectionStart)).toBe(4); // the caret stays
  await page.keyboard.press('Enter');
  await expect(field(page)).toHaveValue(`${STREET}, `);

  await page.keyboard.type('5');
  await expect(option(page, `${STREET}, 5`)).toBeVisible();
  await page.keyboard.press('ArrowDown');
  await expect(option(page, `${STREET}, 5`)).toHaveAttribute('aria-selected', 'true');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('button', { name: 'Доставка додому' })).toBeVisible();
  await expect(list(page)).toBeHidden();

  await page.getByRole('button', { name: 'Інша адреса' }).click();
  await field(page).fill('Нава');
  await expect(list(page)).toBeVisible();
  await page.keyboard.press(tabKey(page));
  await expect(list(page)).toBeHidden();
  await expect(page.getByRole('button', { name: 'Знайти' })).toBeFocused();
});

test('short text, Escape and leaving the field close the list', async ({ page }) => {
  await openEditor(page);
  await field(page).fill(' На ');
  await page.waitForTimeout(1000);
  await expect(list(page)).toBeHidden();

  await field(page).fill('Нава');
  await expect(list(page)).toBeVisible();
  await field(page).fill('На');
  await expect(list(page)).toBeHidden();

  await field(page).fill('Нава');
  await expect(list(page)).toBeVisible();
  await field(page).press('Escape');
  await expect(list(page)).toBeHidden();
  await expect(field(page)).toHaveValue('Нава');

  await field(page).fill('Навар');
  await expect(list(page)).toBeVisible();
  await field(page).blur();
  await expect(list(page)).toBeHidden();

  // Left before the answer: it must not open the list.
  await field(page).fill('Нава');
  await field(page).blur();
  await page.waitForTimeout(1000);
  await expect(list(page)).toBeHidden();
});

test('shown addresses stay while a continued query is slow', async ({ page }) => {
  await openEditor(page);
  await field(page).fill('Київ, Тестова');
  const address = option(page, 'Київ, вулиця Тестова');
  await expect(address).toBeVisible();
  await field(page).fill('Київ, Тестова дуже довго');
  await page.waitForTimeout(1000); // past the 400 ms delay, before the answer 1.5 s later
  expect(await address.isVisible()).toBe(true); // no retry: it must not have vanished
});

test('an address made active during a slow answer is the one that gets chosen', async ({ page }) => {
  await openEditor(page);
  await field(page).fill('Київ, Тестова');
  await expect(option(page, 'Київ, вулиця Тестова')).toBeVisible();
  await field(page).fill('Київ, Тестова Нава дуже довго'); // answered late, with another street
  await page.waitForTimeout(700); // past the 400 ms delay, before the answer
  await field(page).press('ArrowDown');
  const active = page.getByRole('option', { selected: true });
  await expect(active).toHaveText('Київ, вулиця Тестова');
  await page.waitForTimeout(1800); // the answer arrives
  await expect(active).toHaveText('Київ, вулиця Тестова');
  await field(page).press('Enter');
  await expect(field(page)).toHaveValue('Київ, вулиця Тестова, ');
});

test('a slow older answer does not replace a newer one or come back after a search', async ({ page }) => {
  await openEditor(page);
  await field(page).fill('Нава дуже довго');
  await page.waitForTimeout(700); // the request is on its way
  await field(page).fill('Київ, Тестова');
  await expect(option(page, 'Київ, вулиця Тестова')).toBeVisible();
  await page.waitForTimeout(1800);
  await expect(page.getByRole('option')).toHaveText(['Київ, вулиця Тестова']);

  await field(page).fill('Нава дуже довго');
  await page.waitForTimeout(700);
  await field(page).press('Enter'); // the focus stays in the field: no blur closes the list
  await expect(page.getByTestId('silpo-message').filter({ hasText: 'не знайдено' })).toBeVisible();
  await page.waitForTimeout(1500);
  await expect(list(page)).toBeHidden();

  // Closing the editor while an answer is on its way.
  await field(page).fill('Київ, Тестова, 1');
  await page.getByRole('button', { name: 'Знайти' }).click();
  await page.getByRole('button', { name: 'Обрати', exact: true }).click();
  await page.getByRole('button', { name: 'Доставка додому' }).click();
  await page.getByRole('button', { name: 'Підтвердити час' }).click();
  await page.getByRole('button', { name: 'Змінити' }).click();
  await field(page).fill('Нава дуже довго');
  await page.waitForTimeout(700);
  await page.getByRole('button', { name: 'Скасувати' }).press('Enter');
  await page.getByRole('button', { name: 'Змінити' }).click();
  await page.waitForTimeout(1500);
  await expect(list(page)).toBeHidden();
  await expect(page.locator('#blazor-error-ui')).toBeHidden();
});

test('the open list follows the UI rules on a narrow phone', async ({ page }) => {
  await openEditor(page, 320, 568);
  // Start with the field low on the screen, where the list would end under the tab bar.
  await field(page).evaluate((input) => input.scrollIntoView({ block: 'end' }));
  await field(page).fill('Нава');
  await expect(list(page)).toBeVisible();

  const bar = await page.locator('.ui-tabbar').boundingBox();
  await expect.poll(async () => {
    const box = await list(page).boundingBox();
    return box.y + box.height - bar.y;
  }).toBeLessThanOrEqual(0.5);
  expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0);
  for (const box of await Promise.all((await page.getByRole('option').all()).map((item) => item.boundingBox()))) {
    expect(box.height).toBeGreaterThanOrEqual(43.9);
  }

  // The active option is in sight, whichever it is.
  for (let step = 0; step < 2; step++) {
    await field(page).press('ArrowDown');
    await expect(page.getByRole('option').nth(step)).toHaveAttribute('aria-selected', 'true');
    await expect(page.getByRole('option').nth(step)).toBeInViewport({ ratio: 1 });
  }

  if (process.env.SHOTS) {
    for (const width of [390, 1280]) {
      await page.setViewportSize({ width, height: 800 });
      await page.screenshot({ path: `${process.env.SHOTS}/suggest-${width}.png` });
    }
  }
});
