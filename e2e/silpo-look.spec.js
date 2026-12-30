const { test, expect } = require('@playwright/test');
const { register, tabKey } = require('./account');

test.skip(process.env.SILPO_API_STUB !== 'true', 'The cart flow writes to a real cart; it only runs on the stub');

// DESIGN.md: no sideways scrolling, targets from 44px, at most one lime button per section.
async function expectUiRules(page, state) {
  for (const width of [320, 360, 768, 1440]) {
    await page.setViewportSize({ width, height: 800 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth), `${state} ${width}`).toBeLessThanOrEqual(0);

    // A checkbox is hit through its label.
    const small = await page.locator('.ui').locator('a, button, select, summary, input:not([type="checkbox"]):not([type="hidden"]), label:has(input[type="checkbox"])')
      .filter({ visible: true })
      .evaluateAll((elements) => elements
        .filter((el) => el.getBoundingClientRect().height < 43.9 || el.getBoundingClientRect().width < 43.9)
        .map((el) => el.outerHTML.slice(0, 120)));
    expect(small, `${state} ${width}`).toEqual([]);
    const limes = await page.locator('.ui-btn-lime').filter({ visible: true }).evaluateAll((buttons) => {
      const zones = buttons.map((button) => button.closest('section'));
      return { outside: zones.filter((zone) => !zone).length, shared: zones.length - new Set(zones).size };
    });
    expect(limes, `${state} ${width}`).toEqual({ outside: 0, shared: 0 });
  }
}

const fontSize = (field) => expect(field).toHaveCSS('font-size', '16px');
// WebKit's native select ignores the height and grows with its longest option.
const ownSelect = async (select) => {
  await expect(select).toHaveCSS('appearance', 'none');
  expect((await select.boundingBox()).height).toBeGreaterThanOrEqual(43.9);
};

// Tabs forward to the tab bar; nothing focused on the way may lie under a fixed bar.
async function expectFocusClear(page, state) {
  const tab = tabKey(page);
  await page.evaluate(() => { document.activeElement.blur(); window.scrollTo(0, 0); });
  const covered = [];
  for (let step = 0; step < 300; step++) {
    await page.keyboard.press(tab);
    const focus = await page.evaluate(() => {
      const el = document.activeElement;
      if (el.closest('.ui-tabbar')) return { end: true };
      const bars = [...document.querySelectorAll('.ui-tabbar, .ui-planbar')];
      const box = el.getBoundingClientRect();
      const hidden = !el.closest('.ui-planbar') && bars.some((bar) => box.bottom > bar.getBoundingClientRect().top + 0.5);
      return { hidden, html: el.outerHTML.slice(0, 100), bottom: Math.round(box.bottom) };
    });
    if (focus.end) {
      expect(covered, state).toEqual([]);
      return;
    }
    if (focus.hidden) covered.push(`${focus.bottom} ${focus.html}`);
  }
  throw new Error(`${state}: the tab bar was never reached`);
}

test('keyboard focus stays clear of the fixed bars on a phone', async ({ page, browserName }) => {
  // Firefox does not scroll to a focused element that is already partly on screen.
  test.fail(browserName === 'firefox', 'Product defect: a focused recipe card stays partly under the plan bar in Firefox');
  page.setDefaultTimeout(10000);
  await page.setViewportSize({ width: 360, height: 720 });
  await register(page);
  await page.goto('/');
  await page.getByTestId('recipe-card').filter({ hasText: 'Плов' }).getByRole('button', { name: 'Додати: Плов' }).click();
  await expect(page.getByTestId('plan-bar')).toBeVisible();
  await expectFocusClear(page, 'home with a plan');

  await page.goto('/silpo');
  await page.getByRole('link', { name: 'Увійти в Сільпо' }).click();
  await page.getByLabel('Адреса з номером будинку').fill('Київ, Тестова, 1');
  await page.getByRole('button', { name: 'Знайти' }).click();
  await page.getByRole('button', { name: 'Обрати', exact: true }).click();
  await page.getByRole('button', { name: 'Доставка додому' }).click();
  await page.getByRole('button', { name: 'Підтвердити час' }).click();
  await page.getByTestId('silpo-row').first().waitFor();
  await expectFocusClear(page, 'Silpo products');
});

test('the Silpo page follows the UI rules in every state', async ({ page }) => {
  page.setDefaultTimeout(10000);
  await register(page);

  await page.goto('/silpo');
  await page.getByRole('link', { name: 'Увійти в Сільпо' }).waitFor();
  await expectUiRules(page, 'nothing planned, not connected');
  await page.goto('/silpo/connect');
  await expect(page.getByRole('heading', { name: 'Спершу обери рецепт' })).toBeVisible();
  await expectUiRules(page, 'nothing planned');
  await page.getByRole('button', { name: 'Відключити акаунт Сільпо' }).click();

  await page.goto('/');
  await page.getByTestId('recipe-card').filter({ hasText: 'Плов' }).getByRole('button', { name: 'Додати: Плов' }).click();
  await expect(page.getByTestId('plan-bar')).toBeVisible();
  await page.goto('/silpo');
  await page.getByRole('link', { name: 'Увійти в Сільпо' }).waitFor();
  await expect(page.getByRole('heading', { level: 1, name: 'Кошик Сільпо' })).toBeFocused();
  await expectUiRules(page, 'sign in to Silpo');
  await page.getByRole('link', { name: 'Увійти в Сільпо' }).click();

  await page.getByLabel('Адреса з номером будинку').fill('Київ, Тестова, 1');
  await fontSize(page.getByLabel('Адреса з номером будинку'));
  await page.getByRole('button', { name: 'Знайти' }).click();
  await page.getByRole('button', { name: 'Обрати', exact: true }).waitFor();
  await expectUiRules(page, 'address');
  await page.getByRole('button', { name: 'Обрати', exact: true }).click();
  await page.getByRole('button', { name: 'Самовивіз' }).click();
  await page.getByRole('button', { name: 'Обрати магазин' }).click();
  await page.getByRole('button', { name: 'Підтвердити час' }).waitFor();
  await expectUiRules(page, 'pickup slots');
  await page.getByRole('button', { name: 'Доставка додому' }).click();
  await expect(page.getByRole('button', { name: 'Доставка додому' })).toHaveAttribute('aria-pressed', 'true');
  await fontSize(page.getByLabel('Час'));
  await ownSelect(page.getByLabel('Час'));
  await expectUiRules(page, 'delivery slots');
  await page.getByRole('button', { name: 'Підтвердити час' }).click();

  await page.getByTestId('silpo-row').first().waitFor();
  await page.getByTestId('silpo-row').first().getByText('Шукати інакше').click();
  await fontSize(page.getByTestId('silpo-row').first().getByRole('textbox', { name: /^Пошук: / }));
  await expectUiRules(page, 'products');
  const product = page.getByTestId('silpo-row').first().getByRole('combobox');
  await ownSelect(product);
  await product.locator('option').first().evaluate((option) => { option.textContent = 'Дуже довга назва товару '.repeat(5); });
  await expectUiRules(page, 'products with a long name');
  await page.getByRole('button', { name: 'Змінити' }).click();
  await page.getByRole('button', { name: 'Скасувати' }).waitFor();
  await expectUiRules(page, 'changing delivery');
  await page.getByRole('button', { name: 'Скасувати' }).click();
  await page.getByRole('button', { name: 'Додати в кошик' }).click();
  await expect(page.getByTestId('silpo-result')).toContainText('Готово');
  await expectUiRules(page, 'result');
  // The editor adds its own lime button above the result's one.
  await page.getByRole('button', { name: 'Змінити' }).click();
  await page.getByRole('button', { name: 'Підтвердити час' }).waitFor();
  await expect(page.getByTestId('silpo-result')).toBeVisible();
  await expectUiRules(page, 'delivery edited after adding');
  await page.getByRole('button', { name: 'Скасувати' }).click();

  await page.reload();
  await page.getByTestId('silpo-row').first().waitFor();
  await expectUiRules(page, 'already in the cart');

  // A connected page goes on to read the cart, which clears the sign-in error.
  await page.getByRole('button', { name: 'Відключити акаунт Сільпо' }).click();
  await page.getByRole('link', { name: 'Увійти в Сільпо' }).waitFor();
  await page.goto('/silpo?error=unavailable');
  await expect(page.getByRole('alert')).toContainText('Сільпо зараз не відповідає');
  await expectUiRules(page, 'error');
});
