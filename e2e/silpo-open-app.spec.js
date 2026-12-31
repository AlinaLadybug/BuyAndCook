const { test, expect } = require('@playwright/test');
const { register } = require('./account');

test.skip(process.env.SILPO_API_STUB !== 'true', 'The cart flow writes to a real cart; it only runs on the stub');

const appUrl = 'intent://checkout#Intent;scheme=silpo;package=ua.silpo.android;S.browser_fallback_url=https%3A%2F%2Fsilpo.ua%2Fcheckout;end';

const cartLink = page => page.getByRole('link', { name: 'Відкрити кошик у Сільпо' });
const delivery = page => page.getByTestId('silpo-delivery');

async function fillCart(page) {
  page.setDefaultTimeout(10000);
  await register(page);
  await page.getByTestId('recipe-card').filter({ hasText: 'Плов' }).getByRole('button', { name: 'Додати: Плов' }).click();
  await page.getByRole('button', { name: 'Відкрити список' }).click();
  await page.getByRole('button', { name: 'Зібрати кошик у Сільпо' }).click();
  await page.getByRole('link', { name: 'Увійти в Сільпо' }).click();
  await page.getByLabel('Адреса з номером будинку').fill('Київ, Тестова, 1');
  await page.getByRole('button', { name: 'Знайти' }).click();
  await page.getByRole('button', { name: 'Обрати', exact: true }).click();
  await page.getByRole('button', { name: 'Доставка додому' }).click();
  await page.getByRole('button', { name: 'Підтвердити час' }).click();
  // An empty cart has nothing to open.
  await expect(delivery(page)).toBeVisible();
  await expect(cartLink(page)).toHaveCount(0);
  await page.getByRole('button', { name: 'Додати в кошик' }).click();
  const result = page.getByTestId('silpo-result');
  await expect(result).toContainText('Готово');
  // The result panel has the only button of that name.
  await expect(cartLink(page)).toHaveCount(1);
  return result;
}

const agents = {
  'an Android phone': { userAgent: 'Mozilla/5.0 (Linux; Android 10; K) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0 Mobile Safari/537.36' },
  // Chrome on an Android tablet asks for the desktop site and does not say "Android".
  'an Android tablet asking for desktop sites': { userAgent: 'Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0 Safari/537.36', hasTouch: true },
};

for (const [device, options] of Object.entries(agents)) {
  test.describe(device, () => {
    test.use(options);

    // In WebKit and Firefox hasTouch does not raise navigator.maxTouchPoints, which the page reads.
    if (options.hasTouch) {
      test.beforeEach(({ page }) => page.addInitScript(() => Object.defineProperty(Navigator.prototype, 'maxTouchPoints', { get: () => 5 })));
    }

    test('the cart button opens the Silpo app, with the website beside it', async ({ page }) => {
      const result = await fillCart(page);
      const app = result.getByRole('link', { name: 'Відкрити кошик у Сільпо' });
      await expect(app).toHaveAttribute('href', appUrl);
      await expect(app).not.toHaveAttribute('target');
      const site = result.getByRole('link', { name: 'Відкрити на сайті' });
      await expect(site).toHaveAttribute('href', 'https://silpo.ua/checkout');
      await expect(site).toHaveAttribute('target', '_blank');
      await expect(site).toHaveAttribute('rel', 'noopener');
      await expect(result).toContainText('увійди там у той самий акаунт');

      await page.reload();
      const direct = cartLink(delivery(page));
      await expect(direct).toHaveAttribute('href', appUrl);
      await expect(direct).not.toHaveAttribute('target');
      await expect(cartLink(page)).toHaveCount(1);
    });
  });
}

test.describe('a Linux desktop', () => {
  test.use({ userAgent: agents['an Android tablet asking for desktop sites'].userAgent, hasTouch: false });

  test('has the one button to the website', async ({ page }) => {
    const result = await fillCart(page);
    await expect(result.getByRole('link')).toHaveCount(1);
    const link = result.getByRole('link', { name: 'Відкрити кошик у Сільпо' });
    await expect(link).toHaveAttribute('href', 'https://silpo.ua/checkout');
    await expect(link).toHaveAttribute('target', '_blank');
    await expect(result).toContainText('замовлення на сайті Сільпо.');

    await page.reload();
    const direct = cartLink(delivery(page));
    await expect(direct).toHaveAttribute('href', 'https://silpo.ua/checkout');
    await expect(direct).toHaveAttribute('target', '_blank');
    await expect(direct).toHaveAttribute('rel', 'noopener');
    await expect(cartLink(page)).toHaveCount(1);

    // While the delivery is edited the link stays, once, above the times.
    await page.getByRole('button', { name: 'Змінити' }).click();
    await expect(page.getByRole('heading', { name: 'Інший час' })).toBeVisible();
    await expect(delivery(page)).toHaveCount(0);
    await expect(cartLink(page)).toHaveCount(1);

    // And it stays once another address is picked.
    await page.getByLabel('Адреса з номером будинку').fill('Київ, Тестова, 1');
    await page.getByRole('button', { name: 'Знайти' }).click();
    await page.getByRole('button', { name: 'Обрати', exact: true }).click();
    await expect(page.getByRole('button', { name: 'Доставка додому' })).toBeVisible();
    await expect(cartLink(page)).toHaveCount(1);
  });
});
