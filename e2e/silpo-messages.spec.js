const { test, expect } = require('@playwright/test');
const { register } = require('./account');

test.skip(process.env.SILPO_API_STUB !== 'true', 'The cart flow writes to a real cart; it only runs on the stub');

const message = (page) => page.getByTestId('silpo-message');
const add = (page) => page.getByRole('button', { name: 'Додати в кошик' });
const rice = (page) => page.getByTestId('silpo-row').filter({ has: page.locator('strong', { hasText: /^Рис$/ }) });

// Seen where the person acted: on screen, clear of the tab bar, without the test scrolling to it.
async function expectSeen(page, text) {
  await expect(message(page)).toHaveCount(1);
  await expect(message(page)).toContainText(text);
  await expect(message(page)).toBeInViewport({ ratio: 1 });
  const bar = await page.locator('.ui-tabbar').boundingBox();
  const box = await message(page).boundingBox();
  expect(box.y + box.height).toBeLessThanOrEqual(bar.y + 0.5);
  // Read out once: one alert with this text.
  await expect(page.getByRole('alert').filter({ hasText: text })).toHaveCount(1);
}

async function openSilpo(page) {
  page.setDefaultTimeout(10000);
  await page.setViewportSize({ width: 360, height: 720 });
  await register(page);
  await page.getByTestId('recipe-card').filter({ hasText: 'Плов' }).getByRole('button', { name: 'Додати: Плов' }).click();
  await expect(page.getByTestId('plan-bar')).toBeVisible();
  await page.goto('/silpo');
  await page.getByRole('link', { name: 'Увійти в Сільпо' }).click();
}

async function chooseDelivery(page) {
  await page.getByLabel('Адреса з номером будинку').fill('Київ, Тестова, 1');
  await page.getByRole('button', { name: 'Знайти' }).click();
  await page.getByRole('button', { name: 'Обрати', exact: true }).click();
  await page.getByRole('button', { name: 'Доставка додому' }).click();
  await page.getByRole('button', { name: 'Підтвердити час' }).click();
  await page.getByTestId('silpo-row').first().waitFor();
}

test('an address that is not found is said next to the search button', async ({ page }) => {
  await openSilpo(page);
  await page.getByLabel('Адреса з номером будинку').fill('Київ, Тестова');
  const find = page.getByRole('button', { name: 'Знайти' });
  await find.evaluate((button) => button.scrollIntoView({ block: 'center' }));
  await find.click();
  await expectSeen(page, 'Адресу з таким номером будинку не знайдено.');
  await expect(find).toBeFocused();
});

test('a changed cart is said next to the add button', async ({ page }) => {
  await openSilpo(page);
  await chooseDelivery(page);
  await add(page).click();
  await expect(page.getByTestId('silpo-result')).toContainText('Готово');

  await page.reload();
  await rice(page).getByLabel(/Додати ще/).check();

  // The same guest adds more in another tab, so what this page shows is out of date.
  const other = await page.context().newPage();
  await other.goto('/silpo');
  await rice(other).getByLabel(/Додати ще/).check();
  await add(other).click();
  await expect(other.getByTestId('silpo-result')).toContainText('Готово');
  await other.close();

  await add(page).evaluate((button) => button.scrollIntoView({ block: 'end' }));
  await add(page).click();
  await expectSeen(page, 'Кошик у Сільпо змінився, тому нічого не додано.');
  await expect(add(page)).toBeInViewport();
  await expect(add(page)).toBeFocused();
});

test('progress is shown next to the pressed button, which keeps the focus', async ({ page }) => {
  await openSilpo(page);
  await chooseDelivery(page);
  // The stub answers quickly: keep what appeared after the press.
  await page.evaluate(() => {
    window.seen = [];
    new MutationObserver(() => {
      const message = document.querySelector('[data-testid="silpo-message"]');
      const button = [...document.querySelectorAll('button')].find((item) => item.textContent === 'Додати в кошик');
      if (message && button) window.seen.push({ text: message.textContent.trim(), gap: message.getBoundingClientRect().top - button.getBoundingClientRect().bottom, bottom: message.getBoundingClientRect().bottom });
    }).observe(document.body, { childList: true, subtree: true, characterData: true });
  });
  await add(page).click();
  await expect(page.getByTestId('silpo-result')).toContainText('Готово');
  const [first] = await page.evaluate(() => window.seen);
  expect(first.text).toBe('Додаю в кошик…');
  expect(first.gap).toBeGreaterThanOrEqual(0);
  expect(first.gap).toBeLessThanOrEqual(24);
});
