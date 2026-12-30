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

async function chooseDelivery(page, address = 'Київ, Тестова, 1') {
  await page.getByLabel('Адреса з номером будинку').fill(address);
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

  // Closing the editor takes its error with it.
  await chooseDelivery(page);
  await page.getByRole('button', { name: 'Змінити' }).click();
  await page.getByLabel('Адреса з номером будинку').fill('Київ, Тестова');
  await find.click();
  await expect(message(page)).toContainText('не знайдено');
  await page.getByRole('button', { name: 'Скасувати' }).click();
  await expect(page.getByTestId('silpo-delivery')).toBeVisible();
  await expect(message(page)).toHaveCount(0);
  await expect(page.getByRole('alert').filter({ hasText: 'не знайдено' })).toHaveCount(0);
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
      if (message && button) window.seen.push({ focused: document.activeElement === button, text: message.textContent.trim(), gap: message.getBoundingClientRect().top - button.getBoundingClientRect().bottom, bottom: message.getBoundingClientRect().bottom });
    }).observe(document.body, { childList: true, subtree: true, characterData: true });
  });
  await add(page).click();
  await expect(page.getByTestId('silpo-result')).toContainText('Готово');
  const [first] = await page.evaluate(() => window.seen);
  expect(first.text).toBe('Додаю в кошик…');
  expect(first.focused).toBe(true);
  expect(first.gap).toBeGreaterThanOrEqual(0);
  expect(first.gap).toBeLessThanOrEqual(24);
});

// 80 ms each way: the browser learns what happened later than the server does.
async function addLatency(page) {
  await page.routeWebSocket(/_blazor/, (socket) => {
    const server = socket.connectToServer();
    socket.onMessage((data) => setTimeout(() => server.send(data), 80));
    server.onMessage((data) => setTimeout(() => socket.send(data), 80));
  });
}

// Presses at these moments after the first one, in the page itself, so that the timing is exact.
const press = (page, ...later) => add(page).evaluate((button, delays) => {
  button.click();
  delays.forEach((delay) => setTimeout(() => button.click(), delay));
}, later);

const raisins = (page) => page.getByTestId('silpo-row').filter({ has: page.locator('strong', { hasText: /^Родзинки$/ }) });

test('a second press before the message arrives writes nothing', async ({ page }) => {
  await addLatency(page);
  await openSilpo(page);
  await chooseDelivery(page, 'Київ, Тестова, 1 повільно');
  await raisins(page).getByRole('checkbox').uncheck();
  await add(page).click();
  await expect(page.getByTestId('silpo-result')).toContainText('Готово');

  await page.reload();
  await rice(page).getByLabel(/Додати ще/).check();
  const other = await page.context().newPage();
  await other.goto('/silpo');
  await rice(other).getByLabel(/Додати ще/).check();
  await raisins(other).getByRole('checkbox').first().uncheck();
  await add(other).click();
  await expect(other.getByTestId('silpo-result')).toContainText('Готово');

  // The server has answered after 400 + 80 ms, the browser hears of it after 560 ms.
  await press(page, 470);
  await expect(message(page)).toContainText('Кошик у Сільпо змінився');
  await page.waitForTimeout(2000); // long enough for a write to have happened
  await expect(page.getByTestId('silpo-result')).toHaveCount(0);
  await other.reload();
  await expect(raisins(other)).toBeVisible();
  await expect(raisins(other)).not.toContainText('Уже в кошику');

  // A press made on what the person now sees does write.
  await add(page).click();
  await expect(page.getByTestId('silpo-result')).toContainText('Додано в кошик позицій: 1.');
});

test('three presses on an unchanged cart write once', async ({ page }) => {
  await addLatency(page);
  await openSilpo(page);
  await chooseDelivery(page, 'Київ, Тестова, 1 повільно');
  await press(page, 30, 600);
  const result = page.getByTestId('silpo-result');
  await expect(result).toContainText('Готово');
  await page.waitForTimeout(2000);
  await expect(result).not.toContainText('Уже були в кошику');
  await expect(result).not.toContainText('Додано в кошик позицій: 0.');
});

test('the page works when its script does not load', async ({ page }) => {
  await page.route(/SilpoPage\.razor[^/]*\.js/, (route) => route.abort());
  await openSilpo(page);
  await chooseDelivery(page);
  await add(page).click();
  await expect(page.getByTestId('silpo-result')).toContainText('Готово');
});
