const { test, expect } = require('@playwright/test');
const { register, activate } = require('./account');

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

async function openSilpo(page, waitUntil = 'load') {
  page.setDefaultTimeout(10000);
  await page.setViewportSize({ width: 360, height: 720 });
  await register(page);
  await page.getByTestId('recipe-card').filter({ hasText: 'Плов' }).getByRole('button', { name: 'Додати: Плов' }).click();
  await expect(page.getByTestId('plan-bar')).toBeVisible();
  await page.goto('/silpo', { waitUntil });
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
  await activate(find);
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
  await activate(add(page));
  await expectSeen(page, 'Кошик у Сільпо змінився, тому нічого не додано.');
  await expect(add(page)).toBeInViewport();
  await expect(add(page)).toBeFocused();
});

test('progress is shown next to the pressed button, which keeps the focus', async ({ page }) => {
  await openSilpo(page);
  // A quick answer can reach the browser in one frame with the progress, which is then gone before anyone can look.
  await chooseDelivery(page, 'Київ, Тестова, 1 повільно');
  // Gone again once the cart is written: keep what appeared after the press.
  await page.evaluate(() => {
    window.seen = [];
    new MutationObserver(() => {
      const message = document.querySelector('[data-testid="silpo-message"]');
      const button = [...document.querySelectorAll('button')].find((item) => item.textContent === 'Додати в кошик');
      const announced = [...document.querySelectorAll('[role="alert"], [role="status"]')].filter((item) => item.textContent.trim() === message?.textContent.trim()).length;
      if (message && button) window.seen.push({ announced, focused: document.activeElement === button, text: message.textContent.trim(), gap: message.getBoundingClientRect().top - button.getBoundingClientRect().bottom, bottom: message.getBoundingClientRect().bottom });
    }).observe(document.body, { childList: true, subtree: true, characterData: true });
  });
  await activate(add(page));
  await expect(page.getByTestId('silpo-result')).toContainText('Готово');
  const [first] = await page.evaluate(() => window.seen);
  expect(first.text).toBe('Додаю в кошик…');
  expect(first.announced).toBe(1);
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

const SCRIPT = /SilpoPage\.[^/]*js/; // the served name carries a fingerprint

async function blockScript(page) {
  const blocked = [];
  await page.route(SCRIPT, (route) => {
    blocked.push(route.request().url());
    return route.abort();
  });
  return blocked;
}

// Keeps what the server sends until released: the browser still shows what it showed before the press.
async function holdServer(page) {
  let socket;
  let held = null;
  await page.routeWebSocket(/_blazor/, (ws) => {
    socket = ws;
    const server = ws.connectToServer();
    server.onMessage((data) => (held ? held.push(data) : ws.send(data)));
  });
  return {
    hold: () => (held = []),
    release: () => {
      held.forEach((data) => socket.send(data));
      held = null;
    }
  };
}

const confirm = (page) => page.getByRole('button', { name: 'Підтвердити час' });

async function chooseHomeDelivery(page, address) {
  await page.getByLabel('Адреса з номером будинку').fill(address);
  await page.getByRole('button', { name: 'Знайти' }).click();
  await page.getByRole('button', { name: 'Обрати', exact: true }).click();
  await page.getByRole('button', { name: 'Доставка додому' }).click();
  await confirm(page).waitFor();
}

test('the page works when its script does not load', async ({ page }) => {
  const blocked = await blockScript(page);
  await openSilpo(page);
  await chooseDelivery(page);
  await add(page).click();
  await expect(page.getByTestId('silpo-result')).toContainText('Готово');
  expect(blocked.length).toBeGreaterThan(0);
});

test('the page does not wait for a script that never arrives', async ({ page }) => {
  let stalled = 0;
  await page.route(SCRIPT, () => stalled++); // neither served nor refused
  // Firefox and WebKit hold the load event while an import is pending.
  await openSilpo(page, 'domcontentloaded');
  await page.getByLabel('Адреса з номером будинку').fill('Київ, Тестова');
  await page.getByRole('button', { name: 'Знайти' }).click();
  await expect(message(page)).toContainText('не знайдено');
  await chooseDelivery(page);
  expect(stalled).toBeGreaterThan(0);
  await expect(page.locator('#blazor-error-ui')).toBeHidden();
});

test('a tick and an immediate press on the greyed add button write nothing', async ({ page }) => {
  const blocked = await blockScript(page);
  await addLatency(page);
  await openSilpo(page);
  await chooseDelivery(page);
  await add(page).click();
  await expect(page.getByTestId('silpo-result')).toContainText('Готово');
  await page.reload();
  await expect(add(page)).toHaveAttribute('aria-disabled', 'true'); // everything is in the cart

  const extra = await rice(page).getByLabel(/Додати ще/).elementHandle();
  await add(page).evaluate((button, box) => {
    box.click();
    button.click();
  }, extra);
  await expect(add(page)).not.toHaveAttribute('aria-disabled', 'true');
  await page.waitForTimeout(1000); // long enough for a write to have happened
  await expect(page.getByTestId('silpo-result')).toHaveCount(0);

  await add(page).click();
  await expect(page.getByTestId('silpo-result')).toContainText('Додано в кошик позицій: 1.');
  expect(blocked.length).toBeGreaterThan(0);
});

test('a time confirmed while the slots reload does not break the page', async ({ page }) => {
  const blocked = await blockScript(page);
  await openSilpo(page);
  await chooseHomeDelivery(page, 'Київ, Тестова, 1 повільно');

  const button = await confirm(page).elementHandle();
  await page.getByRole('button', { name: 'Доставка додому' }).evaluate((option, late) => {
    option.click();
    late.click();
  }, button);
  await expect(confirm(page)).not.toHaveAttribute('aria-disabled', 'true');
  await expect(page.locator('#blazor-error-ui')).toBeHidden();
  await confirm(page).click();
  await page.getByTestId('silpo-row').first().waitFor();
  expect(blocked.length).toBeGreaterThan(0);
});

test('a late second time confirmation writes once', async ({ page }) => {
  const blocked = await blockScript(page);
  const server = await holdServer(page);
  await openSilpo(page);
  await chooseHomeDelivery(page, 'Київ, Тестова, 1');
  const times = await page.getByLabel('Час').locator('option').allTextContents();

  server.hold();
  await confirm(page).click();
  await page.waitForTimeout(1500); // the server has finished, the browser does not know yet
  await page.getByLabel('Час').selectOption('1');
  await confirm(page).click();
  await page.waitForTimeout(1500);
  server.release();

  await page.getByTestId('silpo-row').first().waitFor();
  await expect(page.getByTestId('silpo-delivery')).toContainText(times[0]);
  expect(blocked.length).toBeGreaterThan(0);
});

const retry = (page) => page.getByRole('button', { name: 'Спробувати ще' });
const delivery = (page) => page.getByRole('heading', { name: 'Доставка', exact: true });
const addressField = (page) => page.getByLabel('Адреса з номером будинку');

// The stub fails the next cart read after an address with these words was looked up.
async function failNextCartRead(page) {
  await page.getByRole('button', { name: 'Змінити' }).click();
  await addressField(page).fill('Київ, Тестова, 1 збій кошика');
  await page.getByRole('button', { name: 'Знайти' }).click();
  await page.getByRole('button', { name: 'Обрати', exact: true }).waitFor();
  await page.reload();
}

test('an unread cart offers no delivery editor, and can be read again in place', async ({ page }) => {
  await openSilpo(page);
  await chooseDelivery(page);
  const chosen = await page.getByTestId('silpo-delivery').textContent();
  await failNextCartRead(page);

  for (const width of [320, 1440]) {
    await page.setViewportSize({ width, height: 720 });
    await expect(message(page)).toContainText('Не вдалося прочитати кошик у Сільпо. Нічого не змінено');
    await expect(message(page)).toBeInViewport({ ratio: 1 });
    await expect(retry(page)).toBeInViewport({ ratio: 1 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(width);
  }

  await expect(page.getByRole('alert').filter({ hasText: 'Не вдалося прочитати кошик' })).toHaveCount(1);
  await expect(page.getByRole('link', { name: 'До списку покупок' })).toHaveAttribute('href', '/?list=1');
  await expect(page.getByRole('heading', { name: 'Куди доставити?' })).toHaveCount(0);
  await expect(addressField(page)).toHaveCount(0);
  await expect(page.getByTestId('silpo-row')).toHaveCount(0);

  await activate(retry(page));
  await page.getByTestId('silpo-row').first().waitFor();
  await expect(page.getByTestId('silpo-delivery')).toHaveText(chosen);
  await expect(retry(page)).toHaveCount(0);
  await expect(message(page)).toHaveCount(0);
  await expect(delivery(page)).toBeFocused();
});

test('a failed product search can be repeated', async ({ page }) => {
  await openSilpo(page);
  await chooseHomeDelivery(page, 'Київ, Тестова, 1 збій пошуку');
  await confirm(page).click();
  await expect(message(page)).toContainText('Не вдалося зв\'язатися із Сільпо.');
  await expect(page.getByTestId('silpo-delivery')).toBeVisible();
  await expect(page.getByTestId('silpo-row')).toHaveCount(0);

  await activate(retry(page));
  await page.getByTestId('silpo-row').first().waitFor();
  await expect(retry(page)).toHaveCount(0);
  await expect(message(page)).toHaveCount(0);
  await expect(delivery(page)).toBeFocused();
});

test('a cart made meanwhile is shown, not replaced', async ({ page }) => {
  await openSilpo(page);
  await chooseHomeDelivery(page, 'Київ, Тестова, 1');

  const other = await page.context().newPage();
  await other.goto('/silpo');
  await chooseHomeDelivery(other, 'Київ, Тестова, 1');
  const times = await other.getByLabel('Час').locator('option').allTextContents();
  await other.getByLabel('Час').selectOption('1');
  await confirm(other).click();
  await other.getByTestId('silpo-row').first().waitFor();
  await other.close();

  await confirm(page).click();
  await expect(message(page)).toContainText('У Сільпо вже є кошик, тому нічого не змінено.');
  await page.getByTestId('silpo-row').first().waitFor();
  await expect(page.getByTestId('silpo-delivery')).toContainText(times[1]);
});

test('an address chosen by hand is not wiped by the retry of a failed address load', async ({ page }) => {
  await openSilpo(page);
  await addressField(page).fill('Тестова, 1 збій адрес') // no Київ: the stub would then hide the other store;
  await page.getByRole('button', { name: 'Знайти' }).click();
  await page.getByRole('button', { name: 'Обрати', exact: true }).waitFor();
  await page.reload();
  await expect(retry(page)).toBeVisible();

  await addressField(page).fill('Нава');
  await page.getByRole('option', { name: 'Наварія, вулиця Вигадана, 3', exact: true }).click();
  await confirm(page).waitFor();
  await expect(retry(page)).toHaveCount(0);
  // The chosen address takes the place of the search; with none chosen again the retry is back.
  await page.getByRole('button', { name: 'Інша адреса' }).click();
  await expect(addressField(page)).toHaveValue('Наварія, вулиця Вигадана, 3');
  await expect(retry(page)).toBeVisible();

  // A search lists addresses with none chosen yet: the retry stays until one is chosen.
  await addressField(page).fill('Київ, Тестова, 1');
  await page.getByRole('button', { name: 'Знайти' }).click();
  const choose = page.getByRole('button', { name: 'Обрати', exact: true });
  await expect(choose).toBeVisible();
  await expect(retry(page)).toBeVisible();
  await choose.click();
  await expect(page.getByRole('button', { name: 'Доставка додому' })).toBeVisible();
  await expect(retry(page)).toHaveCount(0);
  await page.getByRole('button', { name: 'Інша адреса' }).click();
  await expect(addressField(page)).toHaveValue('Київ, Тестова, 1');
});

test('times that did not load are not called "no free time" and can be asked for again', async ({ page }) => {
  await openSilpo(page);
  const failed = page.getByRole('alert').filter({ hasText: 'Не вдалося завантажити вільний час.' });
  const retry = page.getByRole('button', { name: 'Спробувати ще' });
  const confirm = page.getByRole('button', { name: 'Підтвердити час' });
  const address = page.getByLabel('Адреса з номером будинку');

  // For a new address.
  await address.fill('Київ, Тестова, 1 збій часу');
  await page.getByRole('button', { name: 'Знайти' }).click();
  await page.getByRole('button', { name: 'Обрати', exact: true }).click();
  await page.getByRole('button', { name: 'Доставка додому' }).click();
  await expect(failed).toBeVisible();
  await expect(page.getByText('Вільного часу немає.')).toHaveCount(0);
  await activate(retry);
  await expect(confirm).toBeVisible();
  await expect(failed).toHaveCount(0);
  await expect(page.getByRole('heading', { name: 'Доставка', exact: true })).toBeFocused();
  await confirm.click();
  await page.getByTestId('silpo-row').first().waitFor();

  // For the store of the cart that is there.
  await page.getByRole('button', { name: 'Змінити' }).click();
  await address.fill('Київ, Тестова, 1 збій часу');
  await page.getByRole('button', { name: 'Знайти' }).click();
  await page.getByRole('button', { name: 'Скасувати' }).click();
  await page.getByRole('button', { name: 'Змінити' }).click();
  await expect(failed).toBeVisible();
  await expect(page.getByText('Вільного часу немає.')).toHaveCount(0);
  await activate(retry);
  await expect(confirm).toBeVisible();
  await expect(failed).toHaveCount(0);
});

const timesFailed = (page) => page.getByRole('alert').filter({ hasText: 'Не вдалося завантажити вільний час.' });

// The times of a new address, or of the store of the cart that is there.
async function failTimes(page, words, current) {
  if (current) {
    await chooseDelivery(page);
    await page.getByRole('button', { name: 'Змінити' }).click();
  }

  await addressField(page).fill(`Київ, Тестова, 1 ${words}`);
  await page.getByRole('button', { name: 'Знайти' }).click();
  if (current) {
    await page.getByRole('button', { name: 'Скасувати' }).click();
    await page.getByRole('button', { name: 'Змінити' }).click();
  } else {
    await page.getByRole('button', { name: 'Обрати', exact: true }).click();
    await page.getByRole('button', { name: 'Доставка додому' }).click();
  }

  await expect(timesFailed(page)).toBeVisible();
}

test('a second failure to load the times is announced again, and the button keeps the focus', async ({ page }) => {
  await openSilpo(page);
  await failTimes(page, 'двічі збій часу', false);
  await page.evaluate(() => {
    window.announced = 0;
    new MutationObserver((changes) => {
      window.announced += changes.flatMap((change) => [...change.addedNodes])
        .filter((node) => node.matches?.('[role="alert"]') && node.textContent.includes('вільний час')).length;
    }).observe(document.body, { childList: true, subtree: true });
  });
  await activate(retry(page));
  await expect.poll(() => page.evaluate(() => window.announced)).toBe(1);
  await expect(timesFailed(page)).toBeVisible();
  await expect(retry(page)).toBeFocused();
});

for (const [name, current] of [['a new address', false], ['the cart', true]]) {
  test(`a sign-in that expires while the times of ${name} are asked again leaves the focus on the heading`, async ({ page }) => {
    await openSilpo(page);
    await failTimes(page, 'без входу збій часу', current);
    await activate(retry(page));
    await expect(page.getByRole('heading', { name: 'Підключи свій акаунт Сільпо' })).toBeFocused();
  });
}

test('a time picked for a store the cart has left changes nothing and shows the cart', async ({ page }) => {
  await openSilpo(page);
  await chooseDelivery(page);
  await page.getByRole('button', { name: 'Змінити' }).click();
  await expect(page.getByRole('button', { name: 'Підтвердити час' })).toBeVisible();

  // Another tab moves the cart to pickup.
  const other = await page.context().newPage();
  await other.goto('/silpo');
  await other.getByRole('button', { name: 'Змінити' }).click();
  await addressField(other).fill('Київ, Тестова, 1');
  await other.getByRole('button', { name: 'Знайти' }).click();
  await other.getByRole('button', { name: 'Обрати', exact: true }).click();
  await other.getByRole('button', { name: 'Самовивіз' }).click();
  await other.getByRole('button', { name: 'Обрати магазин' }).first().click();
  // The times of the store of the cart come first on the page, those of the new one after them.
  await other.getByRole('button', { name: 'Підтвердити час' }).last().click();
  await expect(other.getByTestId('silpo-delivery')).toContainText('Самовивіз');
  await other.close();

  await page.getByRole('button', { name: 'Підтвердити час' }).click();
  await expect(message(page)).toContainText('Кошик у Сільпо змінився, тому час не змінено.');
  await expect(page.getByTestId('silpo-delivery')).toContainText('Самовивіз');
});
