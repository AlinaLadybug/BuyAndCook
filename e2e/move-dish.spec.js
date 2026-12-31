const { test, expect } = require('@playwright/test');
const { register } = require('./account');
const { recipes } = require('../src/BuyAndCook.Mobile/wwwroot/data/recipes.json');

const plov = recipes.find((recipe) => recipe.id === 'plov-pork');
const week = '/calendar?week=2026-12-30';
const wednesdayLunch = 'обід, середа 30 грудня';
const fridayDinner = 'вечеря, пʼятниця 1 січня';
// The status names the year only when it is not the current one in Kyiv.
const in2027 = new Intl.DateTimeFormat('en', { timeZone: 'Europe/Kyiv', year: 'numeric' }).format(new Date()) === '2027' ? '' : ' 2027';

const ready = (page) => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
// The apostrophe in "пʼятниця" comes from the culture data of the server.
const named = (verb, slot) => new RegExp(`^${verb}: ${plov.name}, ${slot.replace('ʼ', '.')}$`);
const moveButton = (page, slot) => page.getByRole('button', { name: named('Перенести', slot) });
const moveDialog = (page) => page.getByRole('dialog', { name: 'Перенести страву' });
const moved = (page) => page.locator('.ui-moved');
const dishes = (page) => page.locator('.ui-meal li');

// DESIGN.md: no sideways scrolling, targets from 44px.
async function expectUiRules(page) {
  const dialog = moveDialog(page);
  for (const width of [360, 768, 1440]) {
    await page.setViewportSize({ width, height: 900 });
    const overflow = await page.evaluate(() => [document.documentElement, ...document.querySelectorAll('.ui-panel-scroll')]
      .map((el) => el.scrollWidth - el.clientWidth));
    expect(Math.max(...overflow)).toBeLessThanOrEqual(0);

    const targets = dialog.locator('button, input[type="date"], .ui-choices label').filter({ visible: true });
    expect(await targets.count()).toBe(6);
    const small = await targets.evaluateAll((elements) => elements
      .filter((el) => el.getBoundingClientRect().height < 43.9 || el.getBoundingClientRect().width < 43.9)
      .map((el) => `${el.textContent.trim() || el.getAttribute('aria-label') || el.type}: ${el.getBoundingClientRect().height}`));
    expect(small).toEqual([]);
    await expect(dialog.getByRole('button', { name: 'Перенести' })).toBeInViewport();
  }
}

test('moves a planned dish to another day or meal', async ({ page, request, browserName }) => {
  test.setTimeout(120000);
  const account = await register(page);
  const login = await request.post('/api/auth/login', { data: account });
  const headers = { Authorization: `Bearer ${(await login.json()).accessToken}` };
  const api = (slot) => `/api/calendar/${slot}/${plov.id}`;
  const entries = async (from, to) => (await (await request.get(`/api/calendar?from=${from}&to=${to}`, { headers })).json())
    .entries.map((entry) => `${entry.date} ${entry.meal} ${entry.servings}`);
  expect((await request.put(api('2026-12-30/lunch'), { headers, data: { servings: 5 } })).status()).toBe(204);
  await page.goto(week);
  await ready(page);

  // Within the week, by keyboard only.
  await moveButton(page, wednesdayLunch).focus();
  await page.keyboard.press('Enter');
  const dialog = moveDialog(page);
  const date = dialog.getByLabel('Дата');
  const save = dialog.getByRole('button', { name: 'Перенести' });
  // While the year is typed the date passes through years like 0002, which disable the button:
  // the page may still be catching up when the button is focused, so the press is repeated.
  const saveByKeyboard = () => expect(async () => {
    await save.focus();
    await page.keyboard.press('Enter');
    await expect(dialog).toBeHidden({ timeout: 1000 });
  }).toPass({ timeout: 10000 });
  await expect(dialog).toContainText(plov.name);
  await expect(date).toHaveValue('2026-12-30');
  await expect(dialog.getByRole('radio', { name: 'Обід' })).toBeChecked();
  await expect(save).toBeDisabled();
  await expectUiRules(page);
  // Day and month are equal, so the order of the field's parts does not matter.
  // A two-digit year is year 27, which is not offered.
  // Only Chromium takes a two-digit year from the keyboard; Playwright's WebKit takes no typing in a date field at all.
  await date.focus();
  if (browserName === 'chromium') await page.keyboard.type('010127');
  else await date.fill('0027-01-01');
  await expect(date).toHaveValue('0027-01-01');
  await expect(save).toBeDisabled();
  await page.keyboard.press('Escape');
  await moveButton(page, wednesdayLunch).press('Enter');
  await date.focus();
  if (browserName === 'webkit') await date.fill('2027-01-01');
  else await page.keyboard.type('01012027');
  await expect(date).toHaveValue('2027-01-01');
  await dialog.getByRole('radio', { name: 'Обід' }).focus();
  await page.keyboard.press('ArrowDown');
  await expect(dialog.getByRole('radio', { name: 'Вечеря' })).toBeChecked();
  await saveByKeyboard();
  await expect(moved(page)).toHaveText(new RegExp(`^${plov.name} перенесено: вечеря, п.ятниця 1 січня${in2027}$`));
  await expect(moved(page).getByRole('link')).toHaveCount(0);
  await expect(moveButton(page, fridayDinner)).toBeFocused();
  await expect(dishes(page)).toHaveCount(1);
  await expect(dishes(page)).toContainText('5 порцій');
  expect(await entries('2026-12-28', '2027-01-03')).toEqual(['2027-01-01 dinner 5']);

  // To another week, by keyboard: the status leads there.
  await page.keyboard.press('Enter');
  await expect(date).toHaveValue('2027-01-01');
  await expect(moved(page)).toHaveText('');
  await date.focus();
  if (browserName === 'webkit') await date.fill('2027-02-02');
  else await page.keyboard.type('02022027');
  await saveByKeyboard();
  await expect(moved(page)).toContainText(`${plov.name} перенесено: вечеря, вівторок 2 лютого${in2027}`);
  await expect(dishes(page)).toHaveCount(0);
  await expect(page.getByRole('button', { name: new RegExp('^Додати: вечеря, п.ятниця 1 січня$') })).toBeFocused();
  await moved(page).getByRole('link', { name: 'Відкрити той тиждень' }).press('Enter');
  await expect(page).toHaveURL(/week=2027-02-01$/);
  await expect(dishes(page)).toContainText('5 порцій');
  await expect(moved(page)).toHaveText('');

  // A taken place is explained before saving, also when it is in another week.
  expect((await request.put(api('2027-02-04/breakfast'), { headers, data: { servings: 3 } })).status()).toBe(204);
  await moveButton(page, 'вечеря, вівторок 2 лютого').click();
  await date.fill('2027-02-04');
  await expect(save).toBeEnabled();
  await dialog.getByRole('radio', { name: 'Сніданок' }).check();
  await expect(dialog.getByRole('status')).toHaveText('Ця страва тут уже є: 3 порції. Вибери інший день або прийом їжі.');
  await expect(save).toBeDisabled();
  await expectUiRules(page);
  await dialog.getByRole('radio', { name: 'Обід' }).check();
  await expect(dialog.getByRole('status')).toHaveText('');
  await expect(save).toBeEnabled();

  // Taken only after the dialog has read the day: the server refuses.
  expect((await request.put(api('2027-02-04/lunch'), { headers, data: { servings: 4 } })).status()).toBe(204);
  await save.click();
  await expect(dialog.getByRole('alert')).toHaveText('У цьому прийомі їжі вже є ця страва.');
  await expect(dialog.getByRole('status')).toContainText('4 порції');
  await expect(save).toBeDisabled();
  await expect(date).toBeFocused();
  // Another choice takes the refusal away.
  await dialog.getByRole('radio', { name: 'Вечеря' }).check();
  await expect(dialog.getByRole('alert')).toHaveCount(0);
  await expect(dishes(page)).toHaveCount(3);
  expect(await entries('2027-02-01', '2027-02-07')).toEqual(['2027-02-02 dinner 5', '2027-02-04 breakfast 3', '2027-02-04 lunch 4']);

  // Removed elsewhere while the dialog is open.
  expect((await request.delete(api('2027-02-02/dinner'), { headers })).status()).toBe(204);
  await save.click();
  await expect(dialog.getByRole('alert')).toHaveText('Страву вже прибрано.');
  await expect(save).toBeDisabled();
  await expect(date).toBeFocused();
  await date.fill('2027-02-05');
  await dialog.getByRole('radio', { name: 'Обід' }).check();
  await expect(dialog.getByRole('alert')).toHaveText('Страву вже прибрано.');
  await expect(save).toBeDisabled();
  await expect(dishes(page)).toHaveCount(2);
  await page.keyboard.press('Escape');
  await expect(dialog).toBeHidden();
  await expect(page.getByRole('button', { name: 'Додати: вечеря, вівторок 2 лютого', exact: true })).toBeFocused();
  expect(await entries('2027-02-01', '2027-02-07')).toEqual(['2027-02-04 breakfast 3', '2027-02-04 lunch 4']);

  // Added elsewhere after the page was read: the dialog still knows about it.
  expect((await request.put(api('2027-02-04/dinner'), { headers, data: { servings: 7 } })).status()).toBe(204);
  await moveButton(page, 'обід, четвер 4 лютого').click();
  await dialog.getByRole('radio', { name: 'Вечеря' }).check();
  await expect(dialog.getByRole('status')).toContainText('7 порцій');
  await expect(save).toBeDisabled();
});

// The key is still down when the dialog has closed and the focus is on a button that would open one.
test('a held Enter does not reopen a dialog, a new press does', async ({ page, request }) => {
  const account = await register(page);
  const login = await request.post('/api/auth/login', { data: account });
  const headers = { Authorization: `Bearer ${(await login.json()).accessToken}` };
  await request.put(`/api/calendar/2026-12-30/lunch/${plov.id}`, { headers, data: { servings: 2 } });
  await page.goto(week);
  await ready(page);
  await page.evaluate(() => {
    window.openerClicks = 0;
    document.addEventListener('click', (event) => {
      if (event.target.closest('.ui-move, [aria-label^="Додати: "]')) window.openerClicks++;
    }, true);
  });
  const openerClicks = () => page.evaluate(() => window.openerClicks);
  const dialog = moveDialog(page);
  const save = dialog.getByRole('button', { name: 'Перенести' });
  const hold = async (opener) => {
    await expect(save).toBeEnabled();
    await save.focus();
    await page.keyboard.down('Enter');
    await expect(dialog).toBeHidden();
    await expect(opener).toBeFocused();
    const clicks = await openerClicks();
    // A second "down" of a key that is down is its auto-repeat.
    await page.keyboard.down('Enter');
    await page.keyboard.down('Enter');
    await page.keyboard.up('Enter');
    expect(await openerClicks()).toBe(clicks);
    await expect(dialog).toBeHidden();
  };

  // The dish stays in the week: the focus is on its own move button.
  await moveButton(page, wednesdayLunch).press('Enter');
  await dialog.getByRole('radio', { name: 'Вечеря' }).check();
  await hold(moveButton(page, 'вечеря, середа 30 грудня'));
  // At once, with no wait.
  await page.keyboard.press('Enter');
  await expect(dialog).toBeVisible();

  // To another week: the focus is on "Додати" of the old place.
  await dialog.getByLabel('Дата').fill('2027-02-02');
  await hold(page.getByRole('button', { name: 'Додати: вечеря, середа 30 грудня', exact: true }));
  await expect(page.getByRole('dialog')).toHaveCount(0);
  await page.keyboard.press('Enter');
  await expect(page.getByRole('dialog')).toBeVisible();
});
