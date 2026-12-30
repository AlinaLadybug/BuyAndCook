const { test, expect } = require('@playwright/test');

const ready = (page) => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
const dialog = (page) => page.locator('#components-reconnect-modal');
const announcement = (page) => dialog(page).getByRole('status');

async function fits(page, locator) {
  expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0);
  const box = await locator.boundingBox();
  expect(box.x).toBeGreaterThanOrEqual(0);
  expect(box.x + box.width).toBeLessThanOrEqual(page.viewportSize().width);
}

async function onlyButton(page, name) {
  const button = dialog(page).getByRole('button');
  await expect(button).toHaveText(name);
  await expect(button).toBeFocused();
  expect((await button.boundingBox()).height).toBeGreaterThanOrEqual(44);
  await fits(page, dialog(page));
}

// The connection to the server, with a way to cut it for real.
async function connection(page) {
  let socket;
  let rewrite = (message) => message;
  await page.routeWebSocket(/_blazor/, (ws) => {
    socket = ws;
    const server = ws.connectToServer();
    ws.onMessage((message) => server.send(rewrite(message)));
  });
  return {
    async cut() {
      await page.context().setOffline(true);
      await socket.close();
    },
    restore: () => page.context().setOffline(false),
    rewriteToServer: (change) => (rewrite = change)
  };
}

// The app still answers: the search is handled by the server.
async function expectAlive(page) {
  await page.getByLabel('Страва або продукт').fill('плов');
  await expect(page.getByTestId('recipe-card').first()).toContainText(/плов/i);
  await expect.poll(() => new URL(page.url()).searchParams.get('q')).toBe('плов');
}

for (const width of [320, 1440]) {
  test(`a lost connection speaks Ukrainian and can be retried at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 700 });
    await page.clock.install();
    const server = await connection(page);
    await page.goto('/');
    await ready(page);
    await page.evaluate(() => {
      window.heard = [];
      const region = document.querySelector('#components-reconnect-modal [role="status"]');
      new MutationObserver(() => window.heard.push(region.textContent)).observe(region, { childList: true });
    });

    await server.cut();
    await expect(dialog(page)).toContainText('Відновлюємо зв’язок із сервером…');
    await fits(page, dialog(page));

    const countdown = dialog(page).getByText(/Наступна спроба через \d+\sс\./);
    await expect.poll(async () => {
      await page.clock.runFor(1000);
      return countdown.isVisible();
    }, { intervals: [100], timeout: 20000 }).toBe(true);
    await expect(dialog(page).getByText('Відновлюємо зв’язок')).toBeHidden();
    await fits(page, dialog(page));

    const failed = dialog(page).getByRole('paragraph').filter({ hasText: 'Не вдалося відновити зв’язок. Спробуй ще раз або онови сторінку.' });
    await expect.poll(async () => {
      await page.clock.runFor(30000);
      return failed.isVisible();
    }, { intervals: [100], timeout: 40000 }).toBe(true);
    await onlyButton(page, 'Спробувати ще раз');
    await page.clock.runFor(1000);
    expect(await page.evaluate(() => window.heard)).toEqual([
      'Відновлюємо зв’язок із сервером…',
      'Не вдалося підключитися. Пробуємо ще раз.',
      'Не вдалося відновити зв’язок. Спробуй ще раз або онови сторінку.'
    ]);

    await server.restore();
    await dialog(page).getByRole('button', { name: 'Спробувати ще раз' }).click();
    await expect(dialog(page)).toBeHidden();
    await expectAlive(page);
  });

  test(`a paused session speaks Ukrainian and resumes at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 700 });
    await page.goto('/');
    await ready(page);

    await page.evaluate(() => Blazor.pauseCircuit());
    await expect(dialog(page)).toContainText('Сервер призупинив сеанс.');
    await expect(announcement(page)).toHaveText('Сервер призупинив сеанс.');
    await onlyButton(page, 'Продовжити');

    await page.context().setOffline(true);
    await dialog(page).getByRole('button', { name: 'Продовжити' }).click();
    const failed = 'Не вдалося продовжити сеанс. Спробуй ще раз або онови сторінку.';
    await expect(dialog(page).getByRole('paragraph').filter({ hasText: failed })).toBeVisible();
    await expect(announcement(page)).toHaveText(failed);
    await onlyButton(page, 'Продовжити');

    await page.context().setOffline(false);
    await dialog(page).getByRole('button', { name: 'Продовжити' }).click();
    await expect(dialog(page)).toBeHidden();
    await expectAlive(page);
  });

  test(`a server error shows the Ukrainian bar at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 700 });
    const server = await connection(page);
    await page.goto('/');
    await ready(page);
    const bar = page.locator('#blazor-error-ui');
    await expect(bar).toBeHidden();

    // An address outside the app makes the real server fail the circuit.
    server.rewriteToServer((message) => typeof message === 'string'
      ? message
      : Buffer.from(message.toString('latin1').replace('//127.0.0.1', '//127.0.0.2'), 'latin1'));
    await page.evaluate(() => Blazor.navigateTo('/help'));

    await expect(bar).toBeVisible();
    await expect(bar).toContainText('Щось пішло не так. Онови сторінку, щоб продовжити.');
    await expect(dialog(page)).toBeHidden();
    await fits(page, bar);
    // Above the fixed tab bar of a phone.
    const reload = bar.getByRole('link', { name: 'Оновити сторінку' });
    await reload.click({ trial: true });

    await bar.getByRole('button', { name: 'Закрити повідомлення' }).click();
    await expect(bar).toBeHidden();

    server.rewriteToServer((message) => message);
    await page.goto('/');
    await ready(page);
    await expect(bar).toBeHidden();
  });
}

test('the reconnect dialog is seen with reduced motion', async ({ page }) => {
  await page.emulateMedia({ reducedMotion: 'reduce' });
  const server = await connection(page);
  await page.goto('/');
  await ready(page);
  await server.cut();
  await expect(dialog(page)).toContainText('Відновлюємо зв’язок із сервером…');
  await expect(dialog(page)).toHaveCSS('opacity', '1');
});

test('the template pages are gone', async ({ page }) => {
  for (const address of ['/counter', '/weather']) {
    const response = await page.goto(address);
    expect(response.status()).toBe(404);
    await expect(page.getByRole('heading', { level: 1, name: 'Такої сторінки немає' })).toBeVisible();
  }
});
