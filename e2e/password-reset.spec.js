const { test, expect } = require('@playwright/test');
const { register } = require('./account');

// The server runs with Email:UseStub, so the letter is read from /dev/letters instead of a mailbox.
async function letterLink(page, email) {
  let letters = [];
  await expect.poll(async () => {
    letters = await (await page.request.get(`/dev/letters?to=${encodeURIComponent(email)}`)).json();
    return letters.length;
  }).toBe(1);
  return letters[0].text.match(/\S+\/reset-password\?\S+/)[0];
}

// The letter may be there before the browser has finished the form post: wait for the answer page.
async function sendLetter(page) {
  await page.getByRole('button', { name: 'Надіслати листа' }).click();
  await expect(page.getByRole('status')).toContainText('Якщо такий акаунт є');
}

// DESIGN.md: no sideways scrolling, targets from 44px.
async function expectUiRules(page) {
  expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0);
  const small = await page.locator('.ui a.ui-link, .ui a.ui-btn, .ui button, .ui input:not([type=hidden]), .ui-footer a')
    .filter({ visible: true })
    .evaluateAll((elements) => elements
      .filter((el) => el.getBoundingClientRect().height < 43.9 || el.getBoundingClientRect().width < 43.9)
      .map((el) => el.textContent.trim() || el.name));
  expect(small).toEqual([]);
}

for (const width of [360, 1440]) {
  test(`a forgotten password is restored by a letter at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 800 });
    const account = await register(page);
    await page.context().clearCookies();

    await page.goto('/login');
    await expectUiRules(page);
    await page.getByRole('link', { name: 'Не пам\'ятаєш пароль?' }).click();
    await expect(page.getByRole('heading', { level: 1, name: 'Забутий пароль' })).toBeVisible();
    await expectUiRules(page);
    await page.getByLabel('Email').fill(account.email);
    await sendLetter(page);
    await expectUiRules(page);

    const link = await letterLink(page, account.email);
    // Nothing that leaves this page may carry its address.
    const referrers = [];
    page.on('request', (request) => {
      if (!request.isNavigationRequest()) referrers.push(request.headers().referer || '');
    });
    await page.goto(link);
    await page.waitForLoadState('networkidle');
    expect(referrers.filter((referrer) => referrer.includes('reset-password'))).toEqual([]);
    await expectUiRules(page);
    await page.getByLabel('Новий пароль').fill('New-password-2');
    await page.getByRole('button', { name: 'Змінити пароль' }).click();

    await expect(page).toHaveURL(/\/login\?reset=done$/);
    await expect(page.getByRole('status')).toHaveText('Пароль змінено. Увійди з новим паролем.');
    await expectUiRules(page);
    const form = page.locator('form[action="/account/login"]');
    await form.getByLabel('Email').fill(account.email);
    await form.getByLabel('Пароль').fill('New-password-2');
    await form.getByRole('button', { name: 'Увійти' }).click();
    await page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });

    await page.goto(link);
    await expect(page.getByRole('alert')).toContainText('Посилання не діє');
    await expectUiRules(page);
    await page.getByRole('link', { name: 'Надіслати новий лист' }).click();
    await expect(page.getByRole('heading', { level: 1, name: 'Забутий пароль' })).toBeVisible();
  });
}

// An open page is loaded again only when its account stops being valid, never because the connection came back.
const ready = (page) => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });

for (const who of ['a guest', 'a signed-in person']) {
  test(`a lost connection does not reload the page of ${who}`, async ({ page }) => {
    let connections = 0;
    let socket;
    await page.routeWebSocket(/_blazor/, (ws) => {
      connections++;
      socket = ws;
      ws.connectToServer();
    });
    if (who !== 'a guest') await register(page);
    await page.goto('/');
    await ready(page);
    await page.getByTestId('recipe-card').first().getByRole('button').first().click();
    const recipe = page.locator('dialog.ui-recipe-panel');
    await expect(recipe).toHaveAttribute('open', '');
    await page.evaluate(() => (window.stale = true));

    const before = connections;
    await socket.close();
    await expect.poll(() => connections).toBeGreaterThan(before);
    await expect(page.locator('#components-reconnect-modal')).toBeHidden();
    // Long enough for a reload, asked for by the server after the reconnect, to happen.
    await page.waitForTimeout(3000);

    expect(await page.evaluate(() => window.stale)).toBe(true);
    await expect(recipe).toHaveAttribute('open', '');
  });
}

// Another tab signs out and signs in while this one's connection is down. Returns what drops this tab's
// connection and waits for it to come back.
async function switchable(page) {
  let connections = 0;
  let socket;
  await page.routeWebSocket(/_blazor/, (ws) => {
    connections++;
    socket = ws;
    ws.connectToServer();
  });
  return async () => {
    const before = connections;
    await socket.close();
    await expect.poll(() => connections).toBeGreaterThan(before);
  };
}

// A new tab of the same browser, signed out of whatever it had.
async function signedOutTab(context) {
  const tab = await context.newPage();
  await tab.goto('/');
  await ready(tab);
  await tab.locator('.ui-header').getByRole('button', { name: 'Вийти' }).click();
  await expect(tab.locator('.ui-header').getByRole('link', { name: 'Увійти' })).toBeVisible();
  return tab;
}

async function signIn(tab, account) {
  await tab.goto('/login');
  const form = tab.locator('form[action="/account/login"]');
  await form.getByLabel('Email').fill(account.email);
  await form.getByLabel('Пароль').fill(account.password);
  await form.getByRole('button', { name: 'Увійти' }).click();
  await ready(tab);
}

const savedRecipes = (tab) => tab.getByRole('button', { name: /^Збережено: / });

test('a page that reconnects as another account is loaded again and then acts for the second account', async ({ page, context }) => {
  const reconnect = await switchable(page);
  const first = await register(page);
  await page.goto('/');
  await ready(page);
  await page.evaluate(() => (window.stale = true));

  const other = await signedOutTab(context);
  await register(other);
  await reconnect();
  await expect.poll(() => page.evaluate(() => window.stale).catch(() => true)).toBeUndefined();
  await ready(page);

  // What is pressed here now belongs to the second account.
  await page.getByTestId('recipe-card').first().getByRole('button', { name: /^Зберегти: / }).click();
  await expect(savedRecipes(page)).toHaveCount(1);
  await other.goto('/');
  await ready(other);
  await expect(savedRecipes(other)).toHaveCount(1);

  await other.locator('.ui-header').getByRole('button', { name: 'Вийти' }).click();
  await signIn(other, first);
  await expect(other.getByTestId('recipe-card').first()).toBeVisible();
  await expect(savedRecipes(other)).toHaveCount(0);
});

test('a new recipe typed by the first account is not in the second one\'s form', async ({ page, context }) => {
  const reconnect = await switchable(page);
  await register(page);
  await page.goto('/recipes/new');
  const name = page.getByRole('textbox', { name: 'Назва рецепта', exact: true });
  await expect(name).toBeEnabled();
  await name.fill('Борщ першого');
  await name.blur();
  // The draft must be stored, or there is nothing that could show up in the other account's form.
  await expect.poll(() => page.evaluate(() => Object.keys(sessionStorage)
    .filter((key) => key.startsWith('own-recipe:'))
    .map((key) => JSON.parse(sessionStorage.getItem(key)).Name))).toEqual(['Борщ першого']);
  await page.evaluate(() => (window.stale = true));

  await register(await signedOutTab(context));
  await reconnect();
  await expect.poll(() => page.evaluate(() => window.stale).catch(() => true)).toBeUndefined();

  await expect(name).toBeEnabled();
  await expect(name).toHaveValue('');
});

test('signing in again as the same account does not reload an open page', async ({ page, context }) => {
  const reconnect = await switchable(page);
  const account = await register(page);
  await page.goto('/recipes/new');
  const name = page.getByRole('textbox', { name: 'Назва рецепта', exact: true });
  await expect(name).toBeEnabled();
  await name.fill('Мій борщ');
  await page.evaluate(() => (window.stale = true));

  await signIn(await signedOutTab(context), account);
  await reconnect();
  // Only a resumed circuit adds a step, and a reload asked for at the reconnect would have reached the page first.
  await page.getByRole('button', { name: 'Додати крок' }).click();
  await expect(page.getByRole('textbox', { name: 'Крок 2', exact: true })).toBeVisible();

  expect(await page.evaluate(() => window.stale)).toBe(true);
  await expect(name).toHaveValue('Мій борщ');
});

test('a guest page that reconnects after a sign-in is not loaded again', async ({ page, context }) => {
  const reconnect = await switchable(page);
  await page.goto('/');
  await ready(page);
  await page.evaluate(() => (window.stale = true));

  await register(await context.newPage());
  await reconnect();
  // Only a resumed circuit opens the panel, and a reload asked for at the reconnect would have reached the page first.
  await page.getByTestId('recipe-card').first().getByRole('button').first().click();
  await expect(page.locator('dialog.ui-recipe-panel')).toHaveAttribute('open', '');

  expect(await page.evaluate(() => window.stale)).toBe(true);
});

test('a guest page that reconnected as one account is loaded again when it reconnects as another', async ({ page, context }) => {
  const reconnect = await switchable(page);
  // By the footer link: the home page says when its circuit is live, the help page opened directly does not.
  await page.goto('/');
  await ready(page);
  await page.locator('.ui-footer').getByRole('link', { name: 'Допомога' }).click();
  await expect(page.getByRole('searchbox', { name: 'Пошук у допомозі' })).toBeEnabled();
  await page.evaluate(() => (window.stale = true));

  const other = await context.newPage();
  const first = await register(other);
  await reconnect();
  // Within the page: its circuit, now the first account's, opens the recipes.
  await page.getByRole('link', { name: 'До рецептів' }).click();
  await ready(page);
  await expect(page.locator('.ui-header').getByRole('button', { name: 'Вийти' })).toBeVisible();
  expect(await page.evaluate(() => window.stale)).toBe(true);

  await other.goto('/');
  await ready(other);
  await other.locator('.ui-header').getByRole('button', { name: 'Вийти' }).click();
  await register(other);
  await reconnect();
  await expect.poll(() => page.evaluate(() => window.stale).catch(() => true)).toBeUndefined();
  await ready(page);

  await page.getByTestId('recipe-card').first().getByRole('button', { name: /^Зберегти: / }).click();
  await expect(savedRecipes(page)).toHaveCount(1);
  await other.goto('/');
  await ready(other);
  await other.locator('.ui-header').getByRole('button', { name: 'Вийти' }).click();
  await signIn(other, first);
  await expect(other.getByTestId('recipe-card').first()).toBeVisible();
  await expect(savedRecipes(other)).toHaveCount(0);
});

test('an open page is loaded again, once, after a password reset', async ({ page, context: own, browser, baseURL }) => {
  // The server checks open pages once a minute.
  test.setTimeout(180 * 1000);
  const account = await register(page);

  // A second tab that loses its connection before the reset. It is opened first, so the server checks it first.
  const away = await own.newPage();
  let socket;
  let cut = false;
  await away.routeWebSocket(/_blazor/, (ws) => {
    if (cut) return ws.close();
    socket = ws;
    ws.connectToServer();
  });
  await away.route(/_blazor(\/negotiate|\?)/, (route) => (cut ? route.abort() : route.fallback()));
  await away.goto('/');
  await ready(away);
  let awayLoads = 0;
  away.on('load', () => awayLoads++);
  cut = true;
  await socket.close();

  await page.goto('/');
  await ready(page);
  await expect(page.locator('.ui-header').getByRole('button', { name: 'Вийти' })).toBeVisible();
  let loads = 0;
  page.on('load', () => loads++);

  const context = await browser.newContext({ baseURL });
  const other = await context.newPage();
  await other.goto('/forgot-password');
  await other.getByLabel('Email').fill(account.email);
  await sendLetter(other);
  await other.goto(await letterLink(other, account.email));
  await other.getByLabel('Новий пароль').fill('New-password-2');
  await other.getByRole('button', { name: 'Змінити пароль' }).click();
  await expect(other).toHaveURL(/reset=done/);
  await context.close();

  await expect(page.locator('.ui-header').getByRole('link', { name: 'Увійти' })).toBeVisible({ timeout: 120 * 1000 });
  await page.waitForTimeout(3000);
  expect(loads).toBe(1);

  // Its page was taken away and the request to reload was lost with the connection: the reconnect asks again.
  expect(awayLoads).toBe(0);
  cut = false;
  // Not to wait for the next automatic attempt. The page may reload while this is still running.
  await away.evaluate(() => void Blazor.reconnect());
  await expect(away.locator('.ui-header').getByRole('link', { name: 'Увійти' })).toBeVisible({ timeout: 45 * 1000 });
  await away.waitForTimeout(3000);
  expect(awayLoads).toBe(1);
});

async function openResetForm(page) {
  const account = await register(page);
  await page.context().clearCookies();
  await page.goto('/forgot-password');
  await page.getByLabel('Email').fill(account.email);
  await sendLetter(page);
  await page.goto(await letterLink(page, account.email));
  await page.getByLabel('Новий пароль').fill('New-password-2');
}

test('a second press changes the password once', async ({ page }) => {
  let posts = 0;
  await page.route(/\/account\/reset-password/, async (route) => {
    posts++;
    // Slow enough for the second click to land before the answer.
    await new Promise((resolve) => setTimeout(resolve, 1000));
    await route.continue();
  });
  await openResetForm(page);

  // A second press while the first post is on its way. Chromium itself merges an instant double click.
  await page.getByRole('button', { name: 'Змінити пароль' }).evaluate((button) => {
    button.click();
    setTimeout(() => button.click(), 300);
  });

  await expect(page).toHaveURL(/\/login\?reset=done$/);
  expect(posts).toBe(1);
});

test.describe('with scripts off', () => {
  test.use({ javaScriptEnabled: false });

  test('the password can still be changed', async ({ page }) => {
    // Without scripts the registration form leads to a page with no circuit: go straight on.
    await page.goto('/login');
    const form = page.locator('form[action="/account/register"]');
    const email = `e2e-${Date.now()}-noscript@example.com`;
    await form.getByLabel('Email').fill(email);
    await form.getByLabel('Пароль').fill('Test-password-1');
    await form.getByRole('button', { name: 'Зареєструватися' }).click();
    await page.context().clearCookies();
    await page.goto('/forgot-password');
    await page.getByLabel('Email').fill(email);
    await sendLetter(page);
    await page.goto(await letterLink(page, email));
    await page.getByLabel('Новий пароль').fill('New-password-2');
    await page.getByRole('button', { name: 'Змінити пароль' }).click();

    await expect(page).toHaveURL(/\/login\?reset=done$/);
  });
});

// Two copies of the page that do not behave: neither reloads when asked, and both stop confirming renders, so the
// server keeps the handler of an old press. The second sends so many that the server's renderer stalls.
test('a page that ignores the reload can change nothing after a password reset', async ({ page, context, browser, baseURL }) => {
  test.setTimeout(180 * 1000);
  const account = await register(page);

  async function hostile(tab) {
    const copy = { confirms: true, reloadsIgnored: 0, press: undefined };
    await tab.routeWebSocket(/_blazor/, (ws) => {
      const server = ws.connectToServer();
      copy.replay = () => server.send(copy.press);
      ws.onMessage((message) => {
        const text = Buffer.from(message).toString('latin1');
        if (!copy.confirms && text.includes('DispatchEventAsync') && text.includes('"click"')) copy.press ??= message;
        if (copy.confirms || !text.includes('OnRenderCompleted')) server.send(message);
      });
    });
    await tab.goto('/');
    await ready(tab);
    // A navigation answered with 204 leaves the page and its connection where they are.
    await tab.route((url) => url.pathname === '/', (route) => {
      if (!route.request().isNavigationRequest()) return route.fallback();
      copy.reloadsIgnored++;
      return route.fulfill({ status: 204 });
    });
    return copy;
  }

  // What the account holds: [saved recipes, whether there is a plan], as a new page shows it.
  const holds = async (tab) => {
    await tab.goto('/');
    await ready(tab);
    await expect(tab.getByTestId('recipe-card').first()).toBeVisible();
    return [
      await tab.getByRole('button', { name: /^Збережено: / }).count(),
      await tab.getByTestId('plan-bar').count()
    ];
  };

  const card = (tab, index) => tab.getByTestId('recipe-card').nth(index);
  const second = await context.newPage();
  const watcher = await context.newPage();
  const first = await hostile(page);
  const stalled = await hostile(second);

  // The first saves a recipe, and its press can be sent again: it takes the recipe off and puts it back.
  await page.bringToFront();
  first.confirms = false;
  await card(page, 0).getByRole('button', { name: /^Зберегти: / }).click();
  await expect.poll(() => holds(watcher)).toEqual([1, 0]);
  first.replay();
  await expect.poll(() => holds(watcher)).toEqual([0, 0]);
  first.replay();
  await expect.poll(() => holds(watcher)).toEqual([1, 0]);

  // The second adds to the plan and sends that 13 more times: every one is handled, so the plan ends empty.
  await second.bringToFront();
  stalled.confirms = false;
  await card(second, 1).getByRole('button', { name: /^Додати: / }).click();
  await expect(second.getByTestId('plan-bar')).toBeVisible();
  for (let i = 0; i < 13; i++) {
    stalled.replay();
    await second.waitForTimeout(150);
  }
  await expect.poll(() => holds(watcher)).toEqual([1, 0]);
  await watcher.close();

  const other = await browser.newContext({ baseURL });
  const reset = await other.newPage();
  await reset.goto('/forgot-password');
  await reset.getByLabel('Email').fill(account.email);
  await sendLetter(reset);
  await reset.goto(await letterLink(reset, account.email));
  await reset.getByLabel('Новий пароль').fill('New-password-2');
  await reset.getByRole('button', { name: 'Змінити пароль' }).click();
  await expect(reset).toHaveURL(/reset=done/);
  const signIn = reset.locator('form[action="/account/login"]');
  await signIn.getByLabel('Email').fill(account.email);
  await signIn.getByLabel('Пароль').fill('New-password-2');
  await signIn.getByRole('button', { name: 'Увійти' }).click();
  await ready(reset);

  // Both are asked to reload and stay. The first, whose renderer still runs, has had its page taken away.
  await expect.poll(() => first.reloadsIgnored, { timeout: 120 * 1000, intervals: [1000] }).toBeGreaterThan(0);
  await expect.poll(() => stalled.reloadsIgnored, { timeout: 120 * 1000, intervals: [1000] }).toBeGreaterThan(0);
  await expect(page.getByTestId('recipe-card')).toHaveCount(0);

  first.replay();
  stalled.replay();
  await reset.waitForTimeout(3000);
  expect(await holds(reset)).toEqual([1, 0]);
  await other.close();
});
