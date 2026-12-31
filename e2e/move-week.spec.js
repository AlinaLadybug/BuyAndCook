const { test, expect } = require('@playwright/test');
const { register } = require('./account');
const { recipes } = require('../src/BuyAndCook.Mobile/wwwroot/data/recipes.json');

const nameOf = (id) => recipes.find((recipe) => recipe.id === id).name;
const plov = nameOf('plov-pork');
// The year is named only when it is not the current one in Kyiv.
const in2027 = new Intl.DateTimeFormat('en', { timeZone: 'Europe/Kyiv', year: 'numeric' }).format(new Date()) === '2027' ? '' : ' 2027';

const ready = (page) => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
const openButton = (page) => page.getByRole('button', { name: 'Перенести тиждень', exact: true });
const weekDialog = (page) => page.getByRole('dialog', { name: 'Перенести тиждень' });
const status = (page) => page.locator('.ui-moved');
const dishes = (page) => page.locator('.ui-meal li');

// DESIGN.md: no sideways scrolling, targets from 44px.
async function expectUiRules(page, width) {
  for (const size of [320, width]) {
    await page.setViewportSize({ width: size, height: 800 });
    const overflow = await page.evaluate(() => [document.documentElement, ...document.querySelectorAll('.ui-panel-scroll')]
      .map((el) => el.scrollWidth - el.clientWidth));
    expect(Math.max(...overflow)).toBeLessThanOrEqual(0);
    const targets = weekDialog(page).locator('button, input[type="date"]').filter({ visible: true });
    expect(await targets.count()).toBe(3);
    const small = await targets.evaluateAll((elements) => elements
      .filter((el) => el.getBoundingClientRect().height < 43.9 || el.getBoundingClientRect().width < 43.9).length);
    expect(small).toBe(0);
    await expect(weekDialog(page).getByRole('button', { name: 'Перенести', exact: true })).toBeInViewport();
  }
}

for (const width of [360, 1440]) {
  test(`moves a whole week at ${width}px`, async ({ page, request, browserName }) => {
    test.setTimeout(120000);
    await page.setViewportSize({ width, height: 800 });
    // The browser's messages, kept back when asked: the server is then as slow as wanted.
    let holding = false;
    const held = [];
    await page.routeWebSocket(/_blazor/, (ws) => {
      const server = ws.connectToServer();
      ws.onMessage((message) => holding ? held.push(() => server.send(message)) : server.send(message));
      server.onMessage((message) => ws.send(message));
    });
    const account = await register(page);
    const login = await request.post('/api/auth/login', { data: account });
    const headers = { Authorization: `Bearer ${(await login.json()).accessToken}` };
    const add = async (slot, id, servings) => expect((await request.put(`/api/calendar/${slot}/${id}`, { headers, data: { servings } })).status()).toBe(204);
    const entries = async (from, to) => (await (await request.get(`/api/calendar?from=${from}&to=${to}`, { headers })).json())
      .entries.map((entry) => `${entry.date} ${entry.meal} ${entry.recipeId} ${entry.servings}`);
    const listDays = async () => (await (await request.get('/api/list-days', { headers })).json()).dates;

    await page.goto('/calendar?week=2027-03-01');
    await ready(page);
    await expect(page.getByRole('button', { name: 'Додати: обід, понеділок 1 березня', exact: true })).toBeVisible();
    await expect(openButton(page)).toHaveCount(0);

    await add('2027-03-01/lunch', 'plov-pork', 5);
    await add('2027-03-01/dinner', 'borscht-ua', 2);
    await add('2027-03-03/lunch', 'plov-pork', 3);
    await add('2027-03-05/breakfast', 'borscht-ua', 4);
    await add('2027-03-08/lunch', 'plov-pork', 1);
    for (const day of ['2027-03-01', '2027-03-03']) {
      expect((await request.put(`/api/list-days/${day}`, { headers })).status()).toBe(204);
    }
    await page.reload();
    await ready(page);

    // By keyboard. The next week is chosen already, and what will happen is on screen before saving.
    await openButton(page).press('Enter');
    const dialog = weekDialog(page);
    const date = dialog.getByLabel('Будь-яка дата нового тижня');
    const save = dialog.getByRole('button', { name: 'Перенести', exact: true });
    await expect(date).toHaveValue('2027-03-08');
    await expect(dialog).toContainText(`Новий тиждень: 8–14 березня${in2027}`);
    await expect(dialog).toContainText('Буде перенесено 3 страви.');
    await expect(dialog.getByRole('listitem')).toHaveText([`${plov}: обід, понеділок 1 березня`]);
    // Monday keeps a dish, so only Wednesday leaves the list.
    await expect(dialog).toContainText('Зі списку покупок зникнуть дні: середа 3 березня. Нові дні до списку покупок не додаються.');
    await expect(save).toBeEnabled();
    await expectUiRules(page, width);

    // Without a date the reason is said. A year typed with two digits is out of range.
    for (const text of ['', '0027-01-01']) {
      await date.fill(text);
      await expect(dialog).toContainText('Вибери дату нового тижня.');
      await expect(save).toBeDisabled();
    }

    // The same week is not offered.
    await date.fill('2027-03-07');
    await expect(dialog).toContainText('Це той самий тиждень.');
    await expect(save).toBeDisabled();
    // Playwright's WebKit takes no typing in a date field.
    await date.focus();
    if (browserName === 'webkit') await date.fill('2027-04-04');
    else await page.keyboard.type('04042027');
    await expect(dialog).toContainText(`Новий тиждень: 29 березня – 4 квітня${in2027}`);
    await expect(dialog).toContainText('Буде перенесено 4 страви.');
    await expect(dialog.getByRole('listitem')).toHaveCount(0);
    await date.fill('2027-03-08');
    await expect(dialog).toContainText('Буде перенесено 3 страви.');

    // A double press moves once. Both come before the move ends here; after it, see below.
    await save.focus();
    holding = true;
    await page.keyboard.press('Enter');
    await page.keyboard.press('Enter');
    holding = false;
    held.forEach((send) => send());
    await expect(dialog).toBeHidden();
    await expect(page).toHaveURL(/week=2027-03-08$/);
    const report = `Перенесено 3 страви на 8–14 березня${in2027}. На місці залишилося: 1 страва`;
    await expect(status(page)).toHaveText(report);
    await expect(dishes(page)).toHaveCount(4);
    await expect(openButton(page)).toBeFocused();
    await expect(page.getByRole('alert')).toHaveCount(0);
    expect(await entries('2027-03-01', '2027-03-14')).toEqual([
      '2027-03-01 lunch plov-pork 5', '2027-03-08 lunch plov-pork 1', '2027-03-08 dinner borscht-ua 2',
      '2027-03-10 lunch plov-pork 3', '2027-03-12 breakfast borscht-ua 4']);
    expect(await listDays()).toEqual(['2027-03-01']);
    await page.reload();
    await ready(page);
    await expect(dishes(page)).toHaveCount(4);
    await expect(status(page)).toHaveText('');

    // Every dish is taken: the reason is said and nothing can be saved. A long list is cut.
    for (const [slot, id] of [['2027-03-15/lunch', 'plov-pork'], ['2027-03-15/dinner', 'borscht-ua'], ['2027-03-17/lunch', 'plov-pork'], ['2027-03-19/breakfast', 'borscht-ua']]) {
      await add(slot, id, 1);
    }
    await openButton(page).click();
    await expect(dialog).toContainText('Усі страви вже є в тому тижні.');
    await expect(dialog.getByRole('listitem')).toHaveCount(3);
    await expect(dialog).toContainText('і ще 1');
    await expect(save).toBeDisabled();

    // A place taken after the preview: the report says what really happened.
    await date.fill('2027-03-22');
    await expect(dialog).toContainText('Буде перенесено 4 страви.');
    await add('2027-03-22/dinner', 'borscht-ua', 1);
    await save.click();
    await expect(status(page)).toHaveText(`Перенесено 3 страви на 22–28 березня${in2027}. На місці залишилося: 1 страва`);
    await expect(dishes(page)).toHaveCount(4);

    // Removed elsewhere while the dialog is open.
    await openButton(page).click();
    await expect(save).toBeEnabled();
    for (const slot of ['2027-03-22/dinner/borscht-ua', '2027-03-24/lunch/plov-pork', '2027-03-26/breakfast/borscht-ua', '2027-03-22/lunch/plov-pork']) {
      expect((await request.delete(`/api/calendar/${slot}`, { headers })).status()).toBe(204);
    }
    await save.click();
    await expect(dialog.getByRole('alert')).toHaveText('Нічого не перенесено: тут уже немає страв.');
    await expect(save).toBeDisabled();
    await page.keyboard.press('Escape');
    await expect(page.getByRole('button', { name: 'Додати: сніданок, понеділок 22 березня', exact: true })).toBeFocused();
    await expect(openButton(page)).toHaveCount(0);
  });
}

// The second Enter of a double press can find the move done and the focus back on the opening button.
test('a double Enter does not reopen the dialog, a later press does', async ({ page, request }) => {
  // The page's time moves only when told, however slow the run is.
  await page.clock.install();
  // The browser's messages, kept back when asked: a slow move.
  let holding = false;
  const held = [];
  await page.routeWebSocket(/_blazor/, (socket) => {
    const server = socket.connectToServer();
    socket.onMessage((message) => holding ? held.push(() => server.send(message)) : server.send(message));
    server.onMessage((message) => socket.send(message));
  });
  const release = () => {
    holding = false;
    held.splice(0).forEach((send) => send());
  };
  const account = await register(page);
  const login = await request.post('/api/auth/login', { data: account });
  const headers = { Authorization: `Bearer ${(await login.json()).accessToken}` };
  await request.put('/api/calendar/2027-03-01/lunch/plov-pork', { headers, data: { servings: 2 } });
  await page.goto('/calendar?week=2027-03-01');
  await ready(page);
  await openButton(page).press('Enter');
  const dialog = weekDialog(page);
  const save = dialog.getByRole('button', { name: 'Перенести', exact: true });
  await expect(save).toBeEnabled();
  // Clicks that reach the opening button, which is drawn anew with every week.
  await page.evaluate(() => {
    window.openerClicks = 0;
    document.addEventListener('click', (event) => {
      if (event.target.closest('.ui-move-week')) window.openerClicks++;
    }, true);
  });
  const openerClicks = () => page.evaluate(() => window.openerClicks);
  const moved = async (week) => {
    await expect(page).toHaveURL(new RegExp(`week=${week}$`));
    await expect(dialog).toBeHidden();
    await expect(openButton(page)).toBeFocused();
  };

  await page.clock.pauseAt(Date.now() + 2000);
  await save.press('Enter');
  await moved('2027-03-08');
  await page.keyboard.press('Enter');
  expect(await openerClicks()).toBe(0);
  await expect(dialog).toBeHidden();
  await expect(status(page)).toContainText('Перенесено 1 страву');

  await page.clock.runFor(600);
  await page.keyboard.press('Enter');
  await expect(dialog).toBeVisible();
  expect(await openerClicks()).toBe(1);

  // A key held past that time only repeats.
  await expect(save).toBeEnabled();
  await save.focus();
  await page.keyboard.down('Enter');
  await moved('2027-03-15');
  await page.clock.runFor(600);
  await page.keyboard.down('Enter');
  await page.keyboard.up('Enter');
  expect(await openerClicks()).toBe(1);
  await expect(dialog).toBeHidden();
  await page.keyboard.press('Enter');
  await expect(dialog).toBeVisible();

  // The time counts from the first press: a second one on the save button does not start it again.
  await expect(save).toBeEnabled();
  holding = true;
  await save.press('Enter');
  await page.clock.runFor(400);
  await save.press('Enter');
  await page.clock.runFor(200);
  release();
  await moved('2027-03-22');
  await page.keyboard.press('Enter');
  await expect(dialog).toBeVisible();

  // Only the opening button is deaf: the dialog of a slow move still closes by Enter.
  await expect(save).toBeEnabled();
  holding = true;
  await save.press('Enter');
  await dialog.getByRole('button', { name: 'Закрити' }).press('Enter');
  await expect(dialog).toBeHidden();
  release();
});

// Space presses a button on release, so the second press counts both ways, however late it is released.
test('a double Space does not reopen the dialog, a later press does', async ({ page, request }) => {
  await page.clock.install();
  const account = await register(page);
  const login = await request.post('/api/auth/login', { data: account });
  const headers = { Authorization: `Bearer ${(await login.json()).accessToken}` };
  await request.put('/api/calendar/2027-03-01/lunch/plov-pork', { headers, data: { servings: 2 } });
  await page.goto('/calendar?week=2027-03-01');
  await ready(page);
  await openButton(page).press('Space');
  const dialog = weekDialog(page);
  const save = dialog.getByRole('button', { name: 'Перенести', exact: true });
  await expect(save).toBeEnabled();
  const moved = async (week) => {
    await expect(page).toHaveURL(new RegExp(`week=${week}$`));
    await expect(dialog).toBeHidden();
    await expect(openButton(page)).toBeFocused();
  };
  // Clicks that reach the opening button.
  await page.evaluate(() => {
    window.openerClicks = 0;
    document.addEventListener('click', (event) => {
      if (event.target.closest('.ui-move-week')) window.openerClicks++;
    }, true);
  });
  const openerClicks = () => page.evaluate(() => window.openerClicks);

  await page.clock.pauseAt(Date.now() + 2000);
  // Held longer than the time itself: it counts from the release.
  await save.focus();
  await page.keyboard.down('Space');
  await page.clock.runFor(600);
  await page.keyboard.up('Space');
  await moved('2027-03-08');
  await page.keyboard.press('Space');
  expect(await openerClicks()).toBe(0);
  await expect(dialog).toBeHidden();

  await page.clock.runFor(600);
  await page.keyboard.press('Space');
  await expect(dialog).toBeVisible();
  expect(await openerClicks()).toBe(1);

  // Pressed within the time, released after it.
  await expect(save).toBeEnabled();
  await save.press('Space');
  await moved('2027-03-15');
  await page.keyboard.down('Space');
  await page.clock.runFor(600);
  await page.keyboard.up('Space');
  expect(await openerClicks()).toBe(1);
  await expect(dialog).toBeHidden();

  await page.keyboard.press('Space');
  await expect(dialog).toBeVisible();
  expect(await openerClicks()).toBe(2);
});

test('says what happens to listed days when a conflict keeps one listed', async ({ page, request }) => {
  const account = await register(page);
  const login = await request.post('/api/auth/login', { data: account });
  const headers = { Authorization: `Bearer ${(await login.json()).accessToken}` };
  for (const slot of ['2027-03-01/lunch', '2027-03-01/dinner', '2027-03-03/lunch', '2027-03-08/lunch']) {
    await request.put(`/api/calendar/${slot}/plov-pork`, { headers, data: { servings: 2 } });
  }
  expect((await request.put('/api/list-days/2027-03-01', { headers })).status()).toBe(204);
  await page.goto('/calendar?week=2027-03-01');
  await ready(page);
  await openButton(page).click();
  const dialog = weekDialog(page);
  await expect(dialog).toContainText('Нові дні до списку покупок не додаються.');
  await expect(dialog).not.toContainText('зникнуть');

  // No moving dish comes from a listed day: nothing is said about the list.
  await page.keyboard.press('Escape');
  expect((await request.delete('/api/list-days/2027-03-01', { headers })).status()).toBe(204);
  expect((await request.put('/api/list-days/2027-03-03', { headers })).status()).toBe(204);
  await request.put('/api/calendar/2027-03-10/lunch/plov-pork', { headers, data: { servings: 2 } });
  await openButton(page).click();
  await expect(dialog).toContainText('Буде перенесено 1 страву.');
  await expect(dialog).not.toContainText('списку покупок');
});

// The answer the server waits for before it leaves the week is held back: a slow save.
test('closing the dialog during a slow save keeps the person on the week', async ({ page, request }) => {
  let held = null;
  let hold = false;
  await page.routeWebSocket(/_blazor/, (socket) => {
    const server = socket.connectToServer();
    server.onMessage((message) => {
      if (hold && !held && message.includes('isOpen')) {
        const queue = [message];
        held = { queue, release: () => { held = null; hold = false; queue.forEach((one) => socket.send(one)); } };
      } else if (held) {
        held.queue.push(message);
      } else {
        socket.send(message);
      }
    });
  });
  const account = await register(page);
  const login = await request.post('/api/auth/login', { data: account });
  const headers = { Authorization: `Bearer ${(await login.json()).accessToken}` };
  await request.put('/api/calendar/2027-03-01/lunch/plov-pork', { headers, data: { servings: 2 } });
  await page.goto('/calendar?week=2027-03-01');
  await ready(page);
  await openButton(page).press('Enter');
  const dialog = weekDialog(page);
  const date = dialog.getByLabel('Будь-яка дата нового тижня');
  const save = dialog.getByRole('button', { name: 'Перенести', exact: true });
  await expect(save).toBeEnabled();

  hold = true;
  await save.press('Enter');
  await expect(date).not.toBeEditable();
  await expect(save).toHaveAttribute('aria-disabled', 'true');
  await expect(save).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(dialog).toBeHidden();
  await expect.poll(() => held !== null).toBe(true);
  held.release();

  await expect(status(page)).toContainText(`Перенесено 1 страву на 8–14 березня${in2027}`);
  await expect(status(page).getByRole('link', { name: 'Відкрити той тиждень' })).toBeVisible();
  await expect(page).toHaveURL(/week=2027-03-01$/);
  await expect(dishes(page)).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Додати: сніданок, понеділок 1 березня', exact: true })).toBeFocused();
});
