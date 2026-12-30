const { test, expect } = require('@playwright/test');
const { register } = require('./account');
const os = require('os');
const path = require('path');
const { DatabaseSync } = require('node:sqlite');

// The server's own database, as playwright.config.js names it.
const database = process.env.BUYANDCOOK_DB_PATH || path.join(os.tmpdir(), 'buyandcook-e2e', 'buyandcook-e2e.db');
const sql = (statement) => {
  const db = new DatabaseSync(database);
  try {
    db.exec(statement);
  } finally {
    db.close();
  }
};

const card = (page, name) => page.getByTestId('recipe-card').filter({ hasText: name });
const ready = (page) => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
const listPanel = (page) => page.getByRole('dialog', { name: 'Список покупок' });
const list = (page) => page.getByTestId('shopping-list');
const products = (page) => list(page).getByRole('listitem');
const tick = (page, name) => list(page).getByRole('checkbox', { name, exact: true });
const line = (page, name) => products(page).filter({ has: page.getByRole('checkbox', { name, exact: true }) });
const left = (page) => listPanel(page).getByRole('status').filter({ hasText: 'Лишилося' });
const view = (page, name) => listPanel(page).getByRole('button', { name, exact: true });
const groups = (page) => list(page).getByRole('heading', { level: 4 });

async function add(page, ...names) {
  for (const name of names) {
    await card(page, name).getByRole('button', { name: /^Додати: / }).click();
    await expect(card(page, name).getByRole('button', { name: /^У плані: / })).toBeVisible();
  }
}

async function openList(page) {
  await page.getByTestId('plan-bar').getByRole('button', { name: 'Відкрити список' }).click();
  await expect(tick(page, 'Морква')).toBeEnabled();
}

async function reopen(page) {
  await page.reload();
  await ready(page);
  await openList(page);
}

async function remaining(page) {
  const [, open, all] = (await left(page).textContent()).match(/Лишилося (\d+) з (\d+)/);
  return [Number(open), Number(all)];
}

test('ticks a product off, keeps it, and opens it again when more is needed', async ({ page }) => {
  await register(page);
  await add(page, 'Борщ');
  await openList(page);

  const count = await products(page).count();
  expect(await remaining(page)).toEqual([count, count]);

  await tick(page, 'Морква').click();
  await expect(tick(page, 'Морква')).toBeChecked();
  await expect(line(page, 'Морква').locator('.ui-tick span')).toHaveCSS('text-decoration-line', 'line-through');
  await expect(left(page)).toHaveText(`Лишилося ${count - 1} з ${count}`);

  // The name is the label. Quick presses on other lines are not lost, a double click does not undo.
  await list(page).locator('label', { hasText: 'Цибуля' }).dblclick();
  await tick(page, 'Буряк').click();
  await expect(tick(page, 'Цибуля')).toBeChecked();
  await expect(tick(page, 'Буряк')).toBeChecked();
  await expect(left(page)).toHaveText(`Лишилося ${count - 3} з ${count}`);
  await tick(page, 'Буряк').click();
  await expect(tick(page, 'Буряк')).not.toBeChecked();

  await reopen(page);
  await expect(tick(page, 'Морква')).toBeChecked();
  await expect(tick(page, 'Цибуля')).toBeChecked();
  await expect(tick(page, 'Буряк')).not.toBeChecked();

  // Read again when the panel is opened again: unticked in another tab meanwhile.
  const other = await page.context().newPage();
  await other.goto('/');
  await ready(other);
  await openList(other);
  await tick(other, 'Цибуля').click();
  await expect(tick(other, 'Цибуля')).not.toBeChecked();
  await other.close();
  await listPanel(page).getByRole('button', { name: 'Закрити' }).click();
  await openList(page);
  await expect(tick(page, 'Цибуля')).not.toBeChecked();

  // The pilaf needs more carrot than was ticked.
  await listPanel(page).getByRole('button', { name: 'Закрити' }).click();
  await add(page, 'Плов');
  await openList(page);
  await expect(line(page, 'Морква')).toContainText('450 г');
  await expect(tick(page, 'Морква')).not.toBeChecked();
});

test('ticks the whole list and unticks it with one button', async ({ page }) => {
  await register(page);
  await add(page, 'Борщ');
  await openList(page);
  const count = await products(page).count();
  const boxes = list(page).getByRole('checkbox');
  const checked = list(page).locator('input:checked');
  const all = view(page, 'Позначити все купленим');
  const none = view(page, 'Зняти всі позначки');

  await tick(page, 'Морква').click();
  await expect(tick(page, 'Морква')).toBeChecked();
  // From the keyboard: Safari does not focus a button on a mouse click.
  await all.press('Enter');
  await expect(checked).toHaveCount(count);
  await expect(left(page)).toHaveText(`Лишилося 0 з ${count}`);
  await expect(none).toBeFocused();

  await reopen(page);
  await expect(checked).toHaveCount(count);
  await none.press('Enter');
  await expect(checked).toHaveCount(0);
  await expect(left(page)).toHaveText(`Лишилося ${count} з ${count}`);
  await expect(all).toBeFocused();

  await reopen(page);
  await expect(boxes).toHaveCount(count);
  await expect(checked).toHaveCount(0);
  await all.dblclick();
  await expect(none).toBeVisible();
  // Time for a second run, were there one.
  await page.waitForTimeout(1000);
  await expect(checked).toHaveCount(count);
  await reopen(page);
  await expect(checked).toHaveCount(count);

  await view(page, 'За порядком').click();
  await none.click();
  await expect(checked).toHaveCount(0);
  await page.setViewportSize({ width: 320, height: 700 });
  for (const area of [page.locator('html'), listPanel(page).locator('.ui-panel-scroll')]) {
    expect(await area.evaluate((el) => el.scrollWidth - el.clientWidth)).toBeLessThanOrEqual(0);
  }
});

test('a box pressed while all are being ticked does what it showed', async ({ page }) => {
  await register(page);
  await add(page, 'Борщ');
  await openList(page);
  const count = await products(page).count();
  const first = list(page).getByRole('checkbox').first();

  // The last insert takes seconds: the others are stored by then, and the screen still shows them open.
  sql(`CREATE TRIGGER SlowLastTick BEFORE INSERT ON ListTicks
    WHEN (SELECT count(*) FROM ListTicks WHERE UserId = NEW.UserId) = ${count - 1}
    BEGIN SELECT count(*) FROM (WITH RECURSIVE n(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM n WHERE x < 30000000) SELECT x FROM n); END`);
  try {
    await view(page, 'Позначити все купленим').click();
    await page.waitForTimeout(500);
    await expect(first).not.toBeChecked();
    await first.click();
    await expect(view(page, 'Зняти всі позначки')).toBeVisible({ timeout: 30000 });
    // Time for the press on the box to be handled.
    await page.waitForTimeout(1000);
    await expect(first).toBeChecked();
    await expect(left(page)).toHaveText(`Лишилося 0 з ${count}`);
  } finally {
    sql('DROP TRIGGER SlowLastTick');
  }
});

// The cleanup follows the removal and shows nothing when it is done.
const cleanedUp = (page) => page.waitForTimeout(1000);

async function tickAll(page) {
  const boxes = list(page).getByRole('checkbox');
  for (let i = 0; i < await boxes.count(); i++) {
    await boxes.nth(i).click();
    await expect(boxes.nth(i)).toBeChecked();
  }
  await expect(left(page)).toContainText('Лишилося 0 з');
}

test('forgets the ticks of a removed dish', async ({ page }) => {
  await register(page);
  await add(page, 'Борщ');
  await openList(page);
  await tickAll(page);

  await listPanel(page).getByRole('button', { name: /^Прибрати: Борщ/ }).click();
  await expect(list(page)).toHaveCount(0);
  await cleanedUp(page);
  await listPanel(page).getByRole('button', { name: 'Закрити' }).click();

  await add(page, 'Плов');
  await openList(page);
  await expect(left(page)).toHaveText(/Лишилося (\d+) з \1$/);
  await expect(list(page).locator('input:checked')).toHaveCount(0);
});

test('forgets the ticks of a day taken off the list, however it is taken off', async ({ page, request }) => {
  const account = await register(page);
  const login = await request.post('/api/auth/login', { data: account });
  const headers = { Authorization: `Bearer ${(await login.json()).accessToken}` };
  const listDay = async () => {
    expect((await request.put('/api/calendar/2026-12-30/lunch/borscht-ua', { headers, data: { servings: 2 } })).status()).toBe(204);
    expect((await request.put('/api/list-days/2026-12-30', { headers })).status()).toBe(204);
    await page.goto('/?list=1');
    await ready(page);
    await expect(tick(page, 'Морква')).toBeEnabled();
    await expect(tick(page, 'Морква')).not.toBeChecked();
    await tick(page, 'Морква').click();
    await expect(tick(page, 'Морква')).toBeChecked();
  };
  const calendar = async () => {
    await page.goto('/calendar?week=2026-12-30');
    await ready(page);
  };

  await listDay();
  await listPanel(page).getByRole('button', { name: /^Прибрати зі списку: / }).click();
  await expect(list(page)).toHaveCount(0);
  await cleanedUp(page);

  await listDay();
  await calendar();
  const listed = page.getByRole('button', { name: 'День у списку: середа 30 грудня', exact: true });
  await listed.click();
  await expect(page.getByRole('button', { name: 'Додати день у список: середа 30 грудня', exact: true })).toBeVisible();
  await cleanedUp(page);

  await listDay();
  await calendar();
  await page.getByRole('button', { name: /^Прибрати: Борщ/ }).click();
  await expect(page.getByRole('button', { name: /^Прибрати: Борщ/ })).toHaveCount(0);
  await cleanedUp(page);

  await listDay();
});

test('groups the list, remembers the view and works from the keyboard', async ({ page, browserName }) => {
  await register(page);
  await add(page, 'Борщ', 'Плов', 'Сирники', 'Млинці', 'Грецький салат');
  await openList(page);

  await expect(view(page, 'За групами')).toHaveAttribute('aria-pressed', 'true');
  await expect(groups(page).first()).toHaveText('Овочі та фрукти');
  const count = await products(page).count();

  const salt = products(page).filter({ hasText: 'Сіль' }).filter({ has: page.locator('details') });
  await salt.locator('summary').click();
  await view(page, 'За порядком').focus();
  await page.keyboard.press('Enter');
  await expect(view(page, 'За порядком')).toHaveAttribute('aria-pressed', 'true');
  await expect(groups(page)).toHaveCount(0);
  await expect(products(page)).toHaveCount(count);
  await expect(salt.locator('details')).toHaveAttribute('open', '');

  await expect(tick(page, 'Морква')).toHaveAccessibleDescription('450 г');
  const label = list(page).locator('label', { hasText: 'Морква' });
  // Playwright's WebKit keeps the context menu open and swallows the next click: send the press alone there.
  if (browserName === 'webkit') await label.dispatchEvent('mousedown', { button: 2, detail: 2 });
  else await label.click({ button: 'right', clickCount: 2 });
  await tick(page, 'Морква').focus();
  await page.keyboard.press('Space');
  await expect(tick(page, 'Морква')).toBeChecked();
  await expect(tick(page, 'Морква')).toBeFocused();
  await page.keyboard.press('Space');
  await expect(tick(page, 'Морква')).not.toBeChecked();

  await reopen(page);
  await expect(view(page, 'За порядком')).toHaveAttribute('aria-pressed', 'true');
  await expect(groups(page)).toHaveCount(0);
  await view(page, 'За групами').press('Enter');
  await expect(groups(page).first()).toBeVisible();
  await reopen(page);
  await expect(groups(page).first()).toBeVisible();

  for (const width of [360, 768, 1440]) {
    await page.setViewportSize({ width, height: 800 });
    for (const area of [page.locator('html'), listPanel(page).locator('.ui-panel-scroll')]) {
      expect(await area.evaluate((el) => el.scrollWidth - el.clientWidth)).toBeLessThanOrEqual(0);
    }
    const small = await listPanel(page).locator('button, a, summary, label.ui-tick').filter({ visible: true })
      .evaluateAll((elements) => elements
        .filter((el) => el.getBoundingClientRect().height < 43.9 || el.getBoundingClientRect().width < 43.9)
        .map((el) => `${el.textContent.trim()}: ${el.getBoundingClientRect().height}`));
    expect(small).toEqual([]);
    await expect(listPanel(page).locator('.ui-btn-lime')).toHaveCount(1);
  }
});

test('a blocked localStorage breaks nothing', async ({ page }) => {
  await page.addInitScript(() => Object.defineProperty(window, 'localStorage', { get() { throw new Error('blocked'); } }));
  await register(page);
  await add(page, 'Борщ');
  await openList(page);

  await expect(groups(page).first()).toBeVisible();
  await view(page, 'За порядком').click();
  await expect(groups(page)).toHaveCount(0);
  await tick(page, 'Морква').click();
  await expect(tick(page, 'Морква')).toBeChecked();
});

test('copies the open lines, or shows them when the browser refuses', async ({ page, context, browserName }) => {
  // Only Chromium can grant the clipboard; elsewhere keep what the real call managed to write.
  if (browserName === 'chromium') {
    await context.grantPermissions(['clipboard-read', 'clipboard-write']);
  } else {
    await page.addInitScript(() => {
      const write = navigator.clipboard.writeText.bind(navigator.clipboard);
      navigator.clipboard.writeText = (text) => write(text).then(() => { window.copied = text; });
    });
  }
  await register(page);
  await add(page, 'Борщ');
  await openList(page);
  await tick(page, 'Морква').click();
  await expect(tick(page, 'Морква')).toBeChecked();
  const copy = view(page, 'Скопіювати');
  const copied = listPanel(page).getByRole('status').filter({ hasText: 'Список скопійовано.' });
  const clipboard = () => page.evaluate((read) => read ? navigator.clipboard.readText() : window.copied, browserName === 'chromium');
  const [open] = await remaining(page);

  await copy.press('Enter');
  await expect(copied).toBeVisible();
  const grouped = await clipboard();
  expect(grouped).toMatch(/^Овочі та фрукти\n/);
  expect(grouped).toMatch(/\nЦибуля: \d+ /);
  expect(grouped).not.toContain('Морква');

  await view(page, 'За порядком').click();
  await expect(copied).toHaveCount(0);
  await copy.click();
  await expect(copied).toBeVisible();
  const flat = await clipboard();
  expect(flat).not.toContain('Овочі та фрукти');
  expect(flat.split('\n')).toHaveLength(open);

  await reopen(page);
  // Safari and Firefox allow copying only inside the click: the call is made before click() returns.
  await page.evaluate(() => { navigator.clipboard.writeText = () => { window.asked = true; return Promise.resolve(); }; });
  expect(await copy.evaluate((button) => { button.click(); return window.asked === true; })).toBe(true);

  // A clipboard that refuses.
  await page.evaluate(() => { navigator.clipboard.writeText = () => Promise.reject(new Error('refused')); });
  await copy.click();
  const field = listPanel(page).getByRole('textbox', { name: 'Список для копіювання' });
  await expect(field).toHaveValue(flat);
  await expect(field).toHaveAttribute('readonly', '');
  await expect(field).toBeFocused();
  expect(await field.evaluate((el) => el.value.slice(el.selectionStart, el.selectionEnd))).toBe(flat);
  await expect(listPanel(page)).toContainText('Браузер не дав скопіювати.');
});

test('prints the list and nothing else, over several pages when long', async ({ page, browserName }, info) => {
  await page.addInitScript(() => { window.print = () => { window.printed = (window.printed || 0) + 1; }; });
  await register(page);
  // Nothing to copy or print while there is no list.
  await page.getByRole('navigation', { name: 'Розділи' }).getByRole('button', { name: 'Список' }).click();
  await expect(listPanel(page)).toContainText('Додай страву');
  await expect(view(page, 'Скопіювати')).toHaveCount(0);
  await expect(view(page, 'Надрукувати')).toHaveCount(0);
  await listPanel(page).getByRole('button', { name: 'Закрити' }).click();

  await add(page, 'Борщ');
  await openList(page);
  await tick(page, 'Морква').click();
  await expect(tick(page, 'Морква')).toBeChecked();
  // What copying says and shows is for the screen, not for paper.
  for (const [refused, message] of [[false, 'Список скопійовано.'], [true, 'Браузер не дав скопіювати.']]) {
    await page.evaluate((refuse) => {
      navigator.clipboard.writeText = () => refuse ? Promise.reject(new Error('refused')) : Promise.resolve();
    }, refused);
    await view(page, 'Скопіювати').click();
    await expect(page.getByText(message)).toBeVisible();
    await page.emulateMedia({ media: 'print' });
    await expect(page.getByText(message)).toBeHidden();
    await expect(page.locator('.ui-products textarea')).toBeHidden();
    await page.emulateMedia({ media: 'screen' });
  }
  await view(page, 'Надрукувати').click();
  await expect.poll(() => page.evaluate(() => window.printed)).toBe(1);

  const pages = async () => (await page.pdf({ format: 'A5' })).toString('latin1').match(/\/Type\s*\/Page\b/g).length;
  await page.emulateMedia({ media: 'print' });
  const text = await page.locator('body').innerText();
  for (const shown of ['Список покупок', 'Овочі та фрукти', 'Морква', 'Цибуля']) {
    expect(text).toContain(shown);
  }
  for (const hidden of ['Що готуємо', 'Страва дня', 'Сирники', 'Скопіювати', 'За групами', 'Лишилося', 'Позначити все купленим', 'Сільпо', 'Борщ', 'Допомога']) {
    expect(text).not.toContain(hidden);
  }
  // The box is drawn on paper: empty, or ticked.
  const box = (name) => list(page).locator(".ui-tick", { hasText: name }).evaluate((el) => getComputedStyle(el, '::before').content);
  expect(await box('Морква')).toBe('"✓"');
  expect(await box('Цибуля')).toBe('""');
  if (browserName !== 'chromium') {
    info.annotations.push({ type: 'not checked', description: 'the number of sheets: page.pdf exists only in Chromium' });
    return;
  }
  const short = await pages();

  await page.emulateMedia({ media: 'screen' });
  await listPanel(page).getByRole('button', { name: 'Закрити' }).click();
  await add(page, 'Плов', 'Сирники', 'Млинці', 'Грецький салат');
  await openList(page);
  await page.emulateMedia({ media: 'print' });
  expect(await pages()).toBeGreaterThan(Math.max(1, short));
});
