const { test, expect } = require('@playwright/test');
const { register, tabKey } = require('./account');

test.skip(process.env.SILPO_API_STUB !== 'true', 'The cart flow writes to a real cart; it only runs on the stub');
test.use({ viewport: { width: 390, height: 664 } });

const row = (page, name) => page.getByTestId('silpo-row').filter({ has: page.locator('strong', { hasText: new RegExp(`^${name}$`) }) });
const add = (page) => page.getByRole('button', { name: 'Додати в кошик' });
const sum = (page) => page.getByRole('heading', { name: /^Разом приблизно/ });
const toFirstRows = (page) => page.getByTestId('silpo-row').first().evaluate((el) => el.scrollIntoView({ block: 'start' }));

// Wholly on the screen, above the tab bar and under nothing.
const inView = (locator) => expect.poll(() => locator.evaluate((el) => {
  const box = el.getBoundingClientRect();
  const over = document.elementFromPoint(box.left + box.width / 2, box.bottom - 2);
  return box.top >= 0 && box.bottom <= document.querySelector('.ui-tabbar').getBoundingClientRect().top + 0.5 && el.contains(over);
})).toBe(true);

async function products(page, address = 'Київ, Тестова, 1', beforeLast = async () => {}) {
  page.setDefaultTimeout(10000);
  await register(page);
  await page.getByTestId('recipe-card').filter({ hasText: 'Плов' }).getByRole('button', { name: 'Додати: Плов' }).click();
  await expect(page.getByTestId('plan-bar')).toBeVisible();
  await page.goto('/silpo');
  await page.getByRole('link', { name: 'Увійти в Сільпо' }).click();
  await page.getByLabel('Адреса з номером будинку').fill(address);
  await page.getByRole('button', { name: 'Знайти' }).click();
  await page.getByRole('button', { name: 'Обрати', exact: true }).click();
  await page.getByRole('button', { name: 'Доставка додому' }).click();
  await beforeLast();
  await page.getByRole('button', { name: 'Підтвердити час' }).click();
  await page.getByTestId('silpo-row').first().waitFor();
}

test('the total stays above the tab bar, follows a tick and adds from the top of the list', async ({ page }) => {
  await products(page, 'Київ, повільно, 1');
  await toFirstRows(page);
  await inView(add(page));
  await inView(sum(page));

  const before = await sum(page).innerText();
  await row(page, 'Рис').getByRole('checkbox').uncheck();
  await expect(sum(page)).not.toHaveText(before, { useInnerText: true });
  await inView(sum(page));

  // The progress shows inside the panel, and the page does not run off to the end of the list for it.
  const scrolled = await page.evaluate(() => scrollY);
  // A tap where the button is: click() would scroll the page by itself first.
  const button = await add(page).boundingBox();
  await page.mouse.click(button.x + button.width / 2, button.y + button.height / 2);
  await inView(page.getByTestId('silpo-message'));
  expect(await page.evaluate(() => scrollY)).toBe(scrolled);
  await expect(page.getByTestId('silpo-result')).toContainText('Готово');
});

test('a second tap where the previous button was does not add to the cart', async ({ page }) => {
  // Reduced motion turns other animations off, not this one.
  await page.emulateMedia({ reducedMotion: 'reduce' });
  // The hold is stopped as it starts, so a slow machine cannot outlast it before the tap.
  await products(page, undefined, () => page.evaluate(() => {
    window.holds = 0;
    document.addEventListener('animationstart', (event) => {
      if (event.animationName !== 'ui-hold') return;
      window.holds++;
      event.target.getAnimations()[0].pause();
    }, true);
  }));
  const button = await add(page).boundingBox();
  const tap = () => page.mouse.click(button.x + button.width / 2, button.y + button.height / 2);
  await tap();
  // A tick after the tap: the sum has changed, so the server has heard anything sent before it.
  const before = await sum(page).innerText();
  await row(page, 'Рис').getByRole('checkbox').uncheck();
  await expect(sum(page)).not.toHaveText(before, { useInnerText: true });
  await expect(page.locator('[data-testid="silpo-message"], [data-testid="silpo-result"]')).toHaveCount(0);

  // Let go after its 800ms, and neither the sum nor the tick has started it again.
  expect(await add(page).evaluate((el) => el.getAnimations().map((a) => a.effect.getTiming().duration))).toEqual([800]);
  await add(page).evaluate((el) => el.getAnimations()[0].play());
  await expect(add(page)).toHaveCSS('pointer-events', 'auto');
  expect(await page.evaluate(() => window.holds)).toBe(1);
  await tap();
  await expect(page.getByTestId('silpo-result')).toContainText('Готово');
});

test('the panel covers neither a focused control nor the last row', async ({ page }) => {
  await products(page);
  const panel = page.locator('.ui-silpo-total');
  const last = page.getByTestId('silpo-row').last();
  await toFirstRows(page);
  await inView(add(page));

  // Tab through the rows: every stop ends above the panel.
  const tab = tabKey(page);
  await page.getByTestId('silpo-row').first().getByRole('checkbox').focus();
  for (let step = 0; step < 100; step++) {
    await page.keyboard.press(tab);
    await page.evaluate(() => new Promise((done) => requestAnimationFrame(() => requestAnimationFrame(done))));
    const focus = await page.evaluate(() => {
      const el = document.activeElement;
      const total = document.querySelector('.ui-silpo-total');
      return total.contains(el) ? null : { under: el.getBoundingClientRect().bottom - total.getBoundingClientRect().top, html: el.outerHTML.slice(0, 100) };
    });
    if (!focus) break;
    expect(focus.under, focus.html).toBeLessThanOrEqual(0.5);
  }
  await expect(add(page)).toBeFocused();

  // What the page scrolls to, and the last row, stop clear of the panel.
  await toFirstRows(page);
  await last.evaluate((el) => el.scrollIntoView({ block: 'nearest' }));
  await inView(panel);
  expect((await last.boundingBox()).y + (await last.boundingBox()).height).toBeLessThanOrEqual((await panel.boundingBox()).y);

  // With a keyboard open the screen is short: the panel lets go and the edited field stays in sight.
  await page.setViewportSize({ width: 390, height: 350 });
  await expect(panel).toHaveCSS('position', 'static');
  await last.getByText('Шукати інакше').click();
  const field = last.getByRole('textbox', { name: /^Пошук: / });
  await field.fill('рис');
  await inView(field);
});

test('at 320px the total, the over-stock error and the progress stay readable', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 664 });
  await products(page);
  // More than half of the stock goes in first, then as much again: together they are over it.
  const more = page.getByRole('button', { name: 'Більше: Рис' });
  const press = async (times, shown) => {
    for (let i = 0; i < times; i++) await more.click();
    await expect(row(page, 'Рис')).toContainText(shown);
  };
  await press(25, '26 шт');
  await add(page).click();
  await expect(page.getByTestId('silpo-result')).toContainText('Готово');
  await page.reload();
  await row(page, 'Рис').getByLabel(/Додати ще/).check();
  await press(24, '25 шт');

  const error = page.getByRole('alert').filter({ hasText: 'стільки немає' }).and(page.locator('.ui-error'));
  await inView(error);
  await inView(add(page));
  await inView(sum(page));
  expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0);
});
