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
  let blocked = false;
  await page.routeWebSocket(/_blazor/, (ws) => {
    if (blocked) return ws.close();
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
    drop: () => socket.close(),
    async blockTransports() {
      blocked = true;
      await page.route(/_blazor\?/, (route) => route.abort());
      await socket.close();
    },
    allowTransports() {
      blocked = false;
    },
    rewriteToServer: (change) => (rewrite = change)
  };
}

// An address outside the app makes the real server fail the circuit.
async function failServer(page, server, address) {
  server.rewriteToServer((message) => typeof message === 'string'
    ? message
    : Buffer.from(message.toString('latin1').replace('//127.0.0.1', '//127.0.0.2'), 'latin1'));
  await page.evaluate((to) => Blazor.navigateTo(to), address);
  await expect(page.locator('#blazor-error-ui')).toBeVisible();
  server.rewriteToServer((message) => message);
}

async function reloadFromBar(page) {
  await page.evaluate(() => (window.stale = true));
  await Promise.all([
    page.waitForEvent('load'),
    page.locator('#blazor-error-ui').getByRole('link', { name: 'Оновити сторінку' }).click()
  ]);
  await ready(page);
  expect(await page.evaluate(() => window.stale)).toBeUndefined();
  await expect(page.locator('#blazor-error-ui')).toBeHidden();
}

async function openRecipe(page) {
  await page.getByTestId('recipe-card').first().getByRole('button').first().click();
  await expect(page.locator('dialog.ui-recipe-panel')).toHaveAttribute('open', '');
}

// Escape leaves a card at the bottom; the page beside it can be used.
async function expectCard(page) {
  await expect(dialog(page)).toBeVisible();
  await expect(dialog(page)).toHaveCSS('position', 'fixed');
  expect(await dialog(page).evaluate((el) => el.open)).toBe(false);
  const box = await dialog(page).boundingBox();
  expect(Math.abs(page.viewportSize().height - 12 - box.y - box.height)).toBeLessThanOrEqual(1);
  await fits(page, dialog(page));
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

    await page.evaluate(() => {
      window.heard = [];
      const bar = document.querySelector('#blazor-error-ui');
      new MutationObserver(() => window.heard.push(bar.querySelector('p').textContent)).observe(bar, { childList: true, subtree: true });
    });

    await failServer(page, server, '/?q=x');

    await expect(bar).toContainText('Щось пішло не так. Онови сторінку, щоб продовжити.');
    await expect(dialog(page)).toBeHidden();
    await fits(page, bar);
    // Written again after the bar is shown, once.
    await expect.poll(() => page.evaluate(() => window.heard.filter(Boolean)))
      .toEqual(['Щось пішло не так. Онови сторінку, щоб продовжити.']);
    // Above the fixed tab bar of a phone.
    await bar.getByRole('link', { name: 'Оновити сторінку' }).click({ trial: true });

    await page.emulateMedia({ media: 'print' });
    await expect(bar).toBeHidden();
    await page.emulateMedia({ media: 'screen' });

    await bar.getByRole('button', { name: 'Закрити повідомлення' }).click();
    await expect(bar).toBeHidden();

    await page.goto('/');
    await ready(page);
    await failServer(page, server, '/?q=x');
    await reloadFromBar(page);
  });

  test(`an open recipe does not hide the error bar at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 700 });
    const server = await connection(page);
    await page.goto('/');
    await ready(page);
    await openRecipe(page);

    await failServer(page, server, '/?q=x');
    await expect(page.locator('dialog.ui-recipe-panel')).toBeHidden();
    await reloadFromBar(page);
  });

  test(`Escape leaves the retry reachable and the page usable at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 700 });
    await page.clock.install();
    const server = await connection(page);
    await page.goto('/');
    await ready(page);

    await server.cut();
    await expect(dialog(page)).toContainText('Відновлюємо зв’язок із сервером…');
    await page.keyboard.press('Escape');
    await expect.poll(async () => {
      await page.clock.runFor(1000);
      return dialog(page).getByText(/Наступна спроба через/).isVisible();
    }, { intervals: [100], timeout: 20000 }).toBe(true);
    await expectCard(page);
    await page.getByLabel('Страва або продукт').focus();
    // Firefox scrolls to the focused field a moment later, which can undo this: repeat until it holds.
    await expect(async () => {
      await page.evaluate(() => window.scrollTo(0, 600));
      await page.waitForTimeout(200);
      expect(await page.evaluate(() => window.scrollY)).toBe(600);
    }).toPass();

    const button = dialog(page).getByRole('button', { name: 'Спробувати ще раз' });
    await expect.poll(async () => {
      await page.clock.runFor(30000);
      return button.isVisible();
    }, { intervals: [100], timeout: 40000 }).toBe(true);
    await expectCard(page);
    await expect(page.getByLabel('Страва або продукт')).toBeFocused();
    expect(await page.evaluate(() => window.scrollY)).toBe(600);

    await server.restore();
    await button.click();
    await expect(dialog(page)).toBeHidden();
    await expectAlive(page);
  });

  test(`Escape during a stalled first attempt leaves the status at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 700 });
    const server = await connection(page);
    await page.goto('/');
    await ready(page);
    await expect(dialog(page)).toBeHidden();

    let stalled;
    await page.route(/negotiate/, (route) => (stalled = route));
    await server.drop();
    const status = dialog(page).getByRole('paragraph').filter({ hasText: 'Відновлюємо зв’язок із сервером…' });
    await expect(status).toBeVisible();
    await expect.poll(() => Boolean(stalled)).toBe(true);
    await page.keyboard.press('Escape');
    await expectCard(page);
    await expect(status).toBeVisible();

    await stalled.continue();
    await expect(dialog(page)).toBeHidden();
    await expectAlive(page);
  });

  test(`Escape leaves the resume reachable at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 700 });
    await page.goto('/');
    await ready(page);

    await page.evaluate(() => Blazor.pauseCircuit());
    const button = dialog(page).getByRole('button', { name: 'Продовжити' });
    await expect(button).toBeFocused();
    await page.keyboard.press('Escape');
    await expectCard(page);
    await page.emulateMedia({ media: 'print' });
    await expect(dialog(page)).toBeHidden();
    await page.emulateMedia({ media: 'screen' });

    await page.context().setOffline(true);
    await button.click();
    await expect(dialog(page).getByRole('paragraph').filter({ hasText: 'Не вдалося продовжити сеанс.' })).toBeVisible();
    await expectCard(page);

    await page.context().setOffline(false);
    await button.click();
    await expect(dialog(page)).toBeHidden();
    await expectAlive(page);
  });

  test(`a bar shown while reconnecting goes away with the reconnect at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 700 });
    await page.clock.install();
    const server = await connection(page);
    await page.goto('/');
    await ready(page);
    await openRecipe(page);
    const bar = page.locator('#blazor-error-ui');

    // The server answers the negotiation, but no transport gets through: Blazor shows the bar.
    await server.blockTransports();
    await expect.poll(async () => {
      await page.clock.runFor(1000);
      return bar.isVisible();
    }, { intervals: [100], timeout: 30000 }).toBe(true);
    await expect(page.locator('dialog.ui-recipe-panel')).toHaveAttribute('open', '');

    server.allowTransports();
    await expect.poll(async () => {
      await page.clock.runFor(1000);
      return dialog(page).isHidden();
    }, { intervals: [100], timeout: 30000 }).toBe(true);
    await expect(bar).toBeHidden();
    await expect(page.locator('dialog.ui-recipe-panel')).toHaveAttribute('open', '');
  });

  test(`a bar after the last failed attempt leaves the retry reachable at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 700 });
    await page.clock.install();
    const server = await connection(page);
    await page.goto('/');
    await ready(page);

    await server.blockTransports();
    const button = dialog(page).getByRole('button', { name: 'Спробувати ще раз' });
    await expect.poll(async () => {
      await page.clock.runFor(30000);
      return button.isVisible();
    }, { intervals: [100], timeout: 40000 }).toBe(true);
    await expect(page.locator('#blazor-error-ui')).toBeVisible();
    await button.click({ trial: true });
    await page.keyboard.press('Escape');
    await expectCard(page);

    server.allowTransports();
    await button.click();
    await expect(dialog(page)).toBeHidden();
    await expect(page.locator('#blazor-error-ui')).toBeHidden();
    await expectAlive(page);
  });
}

test('the reconnect dialog is seen with reduced motion', async ({ page }) => {
  await page.emulateMedia({ reducedMotion: 'reduce' });
  const server = await connection(page);
  await page.goto('/');
  await ready(page);
  // An unanswered negotiation keeps the first attempt on the screen.
  await page.route(/negotiate/, () => {});
  await server.drop();
  await expect(dialog(page).getByRole('paragraph').filter({ hasText: 'Відновлюємо зв’язок із сервером…' })).toBeVisible();
  await expect(dialog(page)).toHaveCSS('opacity', '1');
  await expect(dialog(page).locator('.components-rejoining-animation')).toBeHidden();
});

test('the template pages are gone', async ({ page }) => {
  for (const address of ['/counter', '/weather']) {
    const response = await page.goto(address);
    expect(response.status()).toBe(404);
    await expect(page.getByRole('heading', { level: 1, name: 'Такої сторінки немає' })).toBeVisible();
  }
});
