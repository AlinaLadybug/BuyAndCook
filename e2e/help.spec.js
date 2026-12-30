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
