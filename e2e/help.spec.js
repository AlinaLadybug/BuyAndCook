const { test, expect } = require('@playwright/test');
const { register, signUp } = require('./account');

const ready = (page) => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
const footerLink = (page) => page.locator('.ui-footer').getByRole('link', { name: 'Допомога' });
const help = (page) => page.locator('.ui-help');
const heading = (page) => page.getByRole('heading', { level: 1, name: 'Допомога' });

// DESIGN.md: no sideways scrolling, targets from 44px; the footer stays clear of the fixed bars.
async function expectUiRules(page) {
  for (const width of [360, 768, 1440]) {
    await page.setViewportSize({ width, height: 800 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0);

    const small = await page.locator('.ui').locator('a.ui-link, a.ui-navlink, a.ui-btn, .ui-footer a, .ui-help a, .ui-tabbar a, .ui-header button')
      .filter({ visible: true })
      .evaluateAll((elements) => elements
        .filter((el) => el.getBoundingClientRect().height < 43.9 || el.getBoundingClientRect().width < 43.9)
        .map((el) => el.textContent.trim()));
    expect(small).toEqual([]);

    await page.evaluate(() => window.scrollTo(0, document.documentElement.scrollHeight));
    expect(await footerLink(page).evaluate((link) => {
      const box = link.getBoundingClientRect();
      return [box.top + 1, box.bottom - 1].every((y) => document.elementFromPoint(box.x + box.width / 2, y) === link);
    })).toBe(true);
  }
}

test('a guest reaches the help from the home page', async ({ page }) => {
  await page.goto('/');
  await ready(page);
  await expectUiRules(page);
  await footerLink(page).click();
  await expect(page).toHaveURL(/\/help$/);
  await expect(heading(page)).toBeVisible();
  await expectUiRules(page);

  await help(page).getByRole('link', { name: 'До рецептів' }).click();
  await expect(page).toHaveURL((url) => url.pathname === '/');
  await page.goto('/help');
  await help(page).getByRole('link', { name: 'Відкрити календар' }).click();
  await expect(page).toHaveURL(/\/login\?ReturnUrl=%2Fcalendar$/);
  await footerLink(page).click();
  await expect(heading(page)).toBeVisible();
  await help(page).getByRole('link', { name: 'Відкрити список' }).click();
  await expect(page).toHaveURL(/\/login\?returnUrl=%2F%3Flist%3D1$/);
  // "Browse without signing in" leads to the recipes and opens nothing for a guest.
  await page.getByRole('link', { name: 'Переглянути рецепти без входу' }).click();
  await ready(page);
  await expect(page.getByTestId('recipe-card').first()).toBeVisible();
  await expect(page.getByRole('dialog')).toHaveCount(0);
  await page.goBack();
  await signUp(page);
  await expect(page.getByRole('dialog', { name: 'Список покупок' })).toBeVisible();
  await page.context().clearCookies();
  await page.goto('/help');
  await help(page).getByRole('link', { name: 'Увійти або зареєструватися' }).click();
  await expect(page).toHaveURL(/\/login\?returnUrl=%2Fhelp$/);
});

test('a signed-in user reaches the help from the calendar', async ({ page }) => {
  await register(page);
  // With a dish in the plan the home page also has the floating plan bar.
  await page.goto('/');
  await ready(page);
  await page.getByTestId('recipe-card').first().getByRole('button', { name: /^Додати: / }).click();
  await expect(page.getByTestId('plan-bar')).toBeVisible();
  await expectUiRules(page);
  await page.goto('/calendar');
  await ready(page);
  await expectUiRules(page);
  await footerLink(page).click();
  await expect(heading(page)).toBeVisible();
  await expect(page.getByRole('button', { name: 'Вийти' })).toBeVisible();
  await expectUiRules(page);

  await help(page).getByRole('link', { name: 'Відкрити календар' }).click();
  await expect(page).toHaveURL(/\/calendar$/);
  await page.goto('/help');
  await help(page).getByRole('link', { name: 'Відкрити список' }).click();
  await expect(page.getByRole('dialog', { name: 'Список покупок' })).toBeVisible();
  await page.goto('/help');
  await help(page).getByRole('link', { name: 'Відкрити кошик Сільпо' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Кошик Сільпо' })).toBeVisible();
});

// The circuit is told the address once, when it starts. Until the server answers, a followed link is not reported to it.
for (const [link, role, title] of [['Відкрити список', 'dialog', 'Список покупок'], ['Відкрити кошик Сільпо', 'heading', 'Кошик Сільпо']]) {
  test(`a link pressed while the connection starts is not lost: ${link}`, async ({ page }) => {
    await register(page);
    // Hold back every answer of the server from the start of the circuit until the link is followed.
    const held = [];
    let started = false;
    let rendered = false;
    let release;
    await page.routeWebSocket(/\/_blazor\?/, (socket) => {
      const server = socket.connectToServer();
      let holding = true;
      socket.onMessage((message) => {
        started ||= message.includes('StartCircuit');
        rendered ||= message.includes('OnRenderCompleted');
        server.send(message);
      });
      server.onMessage((message) => (started && holding ? held.push(message) : socket.send(message)));
      release = () => {
        holding = false;
        held.forEach((message) => socket.send(message));
      };
    });
    await page.goto('/help');
    await expect.poll(() => held.length).toBeGreaterThan(0);
    await help(page).getByRole('link', { name: link }).click();
    // The circuit is silent, so only the fetched page can take the help off the screen.
    await expect(heading(page)).toHaveCount(0);
    release();
    // The fetched page is on screen already: look only after the circuit has drawn over it.
    await expect.poll(() => rendered).toBe(true);
    await expect(page.getByRole(role, { name: title })).toBeVisible();
    await expect(heading(page)).toHaveCount(0);
    // The history is the same as after an ordinary press.
    await page.goBack();
    await expect(heading(page)).toBeVisible();
  });
}

const field = (page) => page.getByRole('searchbox', { name: 'Пошук у допомозі' });
const shown = (page) => help(page).locator('section:visible h2');

test('the search keeps the sections found by title and by term', async ({ page }) => {
  await page.goto('/help');
  await expect(field(page)).toBeEnabled();
  await expect(shown(page)).toHaveCount(10);

  await field(page).fill('СПИСОК покуп');
  await expect(shown(page)).toHaveText(['Список покупок']);
  await expect(page.getByRole('status').filter({ hasText: 'Знайдено' })).toHaveText('Знайдено: 1 розділ');
  // Enter neither reloads the page nor loses the text.
  await page.evaluate(() => { window.stayed = true; });
  await field(page).press('Enter');
  await expect(field(page)).toHaveValue('СПИСОК покуп');
  await expect(shown(page)).toHaveCount(1);
  expect(await page.evaluate(() => window.stayed)).toBe(true);

  await field(page).fill('порції');
  await expect(shown(page)).toHaveText(['План і календар']);
  await field(page).fill('грами');
  await expect(shown(page)).toHaveText(['Список покупок']);
  await field(page).fill('пароль email');
  await expect(shown(page)).toHaveText(['Не вдається увійти']);
  // A provider finds the section only where the section names it.
  const named = (await page.locator('#vhid').textContent()).includes('Google');
  await field(page).fill('google');
  await expect(shown(page)).toHaveCount(named ? 1 : 0);

  await page.getByRole('button', { name: 'Стерти пошук' }).click();
  await expect(field(page)).toBeFocused();
  await expect(shown(page)).toHaveCount(10);
});

test('a search without a match says what to do and shows everything again', async ({ page }) => {
  await page.goto('/help');
  await expect(field(page)).toBeEnabled();
  const status = help(page).getByRole('status');
  await expect(status).toHaveText('');
  // Punctuation alone searches for nothing: everything stays, without a count.
  for (const query of ['?!', '-']) {
    await field(page).fill(query);
    await expect(page.getByRole('button', { name: 'Стерти пошук' })).toBeVisible();
    await expect(shown(page)).toHaveCount(10);
    await expect(status).toHaveText('');
    // Cleared, so that the next case cannot pass on this one's render.
    await field(page).fill('');
    await expect(page.getByRole('button', { name: 'Стерти пошук' })).toBeHidden();
  }
  await field(page).fill('абракадабра');
  await expect(shown(page)).toHaveCount(0);
  // Announced without the query, which is only shown.
  await expect(status).toHaveText('Нічого не знайдено');
  await expect(help(page).getByText('Нічого не знайшли за запитом «абракадабра»')).toBeVisible();
  await expect(help(page).getByText('Напиши інакше або коротше')).toBeVisible();
  await expect(help(page).getByText('є адреса підтримки')).toBeVisible();
  await page.getByRole('button', { name: 'Показати всі розділи' }).click();
  await expect(shown(page)).toHaveCount(10);
  await expect(field(page)).toHaveValue('');
  await expect(field(page)).toBeFocused();
  await expect(status).toHaveText('');
});

test('the search fits every width', async ({ page }) => {
  await page.goto('/help');
  await expect(field(page)).toBeEnabled();
  for (const [query, titles] of [['список', ['Список покупок']], ['абракадабра'.repeat(8), []]]) {
    await field(page).fill(query);
    await expect(shown(page)).toHaveText(titles);
    await expect(help(page).getByRole('status')).toContainText(titles.length ? 'Знайдено: 1' : 'Нічого не знайдено');
    for (const width of [320, 360, 768, 1440]) {
      await page.setViewportSize({ width, height: 800 });
      expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0);
      const small = await page.locator('.ui-help-finder input, .ui-help-finder button, .ui-help button, .ui-help a')
        .filter({ visible: true })
        .evaluateAll((elements) => elements
          .filter((el) => el.getBoundingClientRect().height < 43.9 || el.getBoundingClientRect().width < 43.9)
          .map((el) => el.outerHTML));
      expect(small).toEqual([]);
    }
  }
});

const signInHeading = (page) => page.getByRole('heading', { level: 2, name: 'Не вдається увійти' });

async function expectOnSignInHelp(page) {
  await expect(field(page)).toBeEnabled();
  await expect(signInHeading(page)).toBeFocused();
  await expect(signInHeading(page)).toBeInViewport();
  expect(await page.evaluate(() => window.scrollY)).toBeGreaterThan(0);
}

test('the focus lands on the sign-in section, from the address and from the login page', async ({ page }) => {
  await page.setViewportSize({ width: 360, height: 640 });
  await page.goto('/help#vhid');
  await expectOnSignInHelp(page);
  await page.goto('/login');
  await page.getByRole('link', { name: 'Не вдається увійти?' }).click();
  await expect(page).toHaveURL(/\/help#vhid$/);
  await expectOnSignInHelp(page);
  // Without the hash the heading of the page takes it, as before.
  await page.goto('/help');
  await expect(heading(page)).toBeFocused();
});

test('the sign-in section does not take the focus from where the person has put it', async ({ page }) => {
  // The circuit starts only after the person has moved.
  let release;
  const held = new Promise((resolve) => { release = resolve; });
  let asked = false;
  let answered = false;
  await page.routeWebSocket(/\/_blazor\?/, async (socket) => {
    await held;
    const server = socket.connectToServer();
    socket.onMessage((message) => {
      answered ||= asked && message.includes('EndInvokeJSFromDotNet');
      server.send(message);
    });
    server.onMessage((message) => {
      asked ||= message.includes('focusBySelector');
      socket.send(message);
    });
  });
  await page.goto('/help#vhid');
  await footerLink(page).focus();
  await page.keyboard.press('Shift+Tab');
  release();
  await expect(field(page)).toBeEnabled();
  // The focus is moved after the render: look only once the browser has done what it was asked.
  await expect.poll(() => answered).toBe(true);
  await expect(signInHeading(page)).not.toBeFocused();
});

test('the help gives the support address, also after a search and at 320px', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 640 });
  await page.goto('/help');
  await expect(field(page)).toBeEnabled();
  await field(page).fill('підтримка');
  await expect(shown(page)).toHaveText(['Написати в підтримку']);
  const address = help(page).getByRole('link', { name: 'olegolegovich1996@gmail.com' });
  await expect(address).toHaveAttribute('href', 'mailto:olegolegovich1996@gmail.com');
  await expect(address).toBeInViewport();
  expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0);
  await page.screenshot({ path: '/tmp/support-320.png', fullPage: true });
});
