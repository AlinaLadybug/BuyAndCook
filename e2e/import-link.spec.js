const { test, expect } = require('@playwright/test');
const { register, activate } = require('./account');

// Invented pages of StubRecipePageSource (RecipeImport__UseStub): nothing is fetched from the internet.
const site = 'https://recipes.example';
const ready = (page) => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
const link = (page) => page.getByLabel('Посилання на рецепт');
const button = (page) => page.getByRole('button', { name: /^(Заповнити з посилання|Завантажую…)$/ });
const name = (page) => page.getByLabel('Назва рецепта');
const filled = (page) => page.locator('#f-imported');
const imported = 'Вигаданий борщ із тестів';

async function open(page) {
  page.setDefaultTimeout(10000);
  await register(page);
  await page.goto('/recipes/new');
  await expect(button(page)).toBeEnabled();
}

async function load(page, path) {
  await link(page).fill(site + path);
  await activate(button(page));
}

test('a link fills the form, which is saved only by the person', async ({ page }) => {
  await open(page);
  await load(page, '/old-borshch');

  await expect(filled(page)).toBeFocused();
  await expect(filled(page)).toContainText('Кількість не розпізнано: 1.');
  await expect(name(page)).toHaveValue(imported);
  await expect(page.getByLabel('Інгредієнт 1: назва')).toHaveValue('Олії');
  await expect(page.getByLabel('Інгредієнт 1: кількість')).toHaveValue('2');
  await expect(page.getByLabel('Інгредієнт 1: одиниця')).toHaveValue('ст. л.');
  await expect(page.getByLabel('Інгредієнт 3: назва')).toHaveValue('трохи вигаданої зелені на око 2');
  await expect(page.getByLabel('Крок 2', { exact: true })).toHaveValue('Звари борщ.');
  await expect(page.getByLabel('Порції')).toHaveValue('4');
  await expect(page.getByLabel('Час: години')).toHaveValue('1');
  await expect(page.getByLabel('Час: хвилини')).toHaveValue('30');
  await expect(page.getByLabel('Автор')).toHaveValue('Тестовий Кухар');
  await expect(page.getByLabel('Посилання на джерело')).toHaveValue(`${site}/borshch`);

  // A reload keeps the import, and nothing was saved by it.
  page.on('dialog', (dialog) => dialog.accept());
  await page.reload();
  await expect(name(page)).toHaveValue(imported);
  await expect(filled(page)).toBeVisible();
  await expect(link(page)).toHaveValue(`${site}/old-borshch`);
  await page.goto('/saved');
  await ready(page);
  await expect(page.getByRole('link', { name: imported })).toHaveCount(0);

  await page.goto('/recipes/new');
  await expect(name(page)).toHaveValue(imported);
  await activate(page.getByRole('button', { name: 'Зберегти рецепт' }));
  await expect(page.getByRole('dialog', { name: imported })).toContainText('Звари борщ.');
});

const question = (page) => page.getByRole('alertdialog');
const replace = (page) => page.getByRole('button', { name: 'Замінити', exact: true });
const keep = (page) => page.getByRole('button', { name: 'Залишити моє' });
const save = (page) => page.getByRole('button', { name: 'Зберегти рецепт' });

// The connection to the server: its messages can be held, the browser's can be lost, and it can be dropped.
async function connection(page) {
  const state = { held: null, queued: null, deaf: false, socket: null, server: null };
  await page.routeWebSocket(/_blazor/, (ws) => {
    state.socket = ws;
    state.held = null;
    state.queued = null;
    state.deaf = false;
    const server = (state.server = ws.connectToServer());
    ws.onMessage((message) => {
      if (state.queued) state.queued.push(message);
      else if (!state.deaf) server.send(message);
    });
    server.onMessage((message) => (state.held ? state.held.push(message) : ws.send(message)));
  });
  return {
    hold: () => (state.held = []),
    count: () => state.held.length,
    release: () => {
      state.held.forEach((message) => state.socket.send(message));
      state.held = null;
    },
    lose: () => (state.deaf = true),
    drop: () => state.socket.close(),
    // What the browser says waits here; pass() lets the matching messages through, in their order.
    queue: () => (state.queued = []),
    pass: (text) => {
      const passed = state.queued.filter((message) => message.includes(text));
      state.queued = state.queued.filter((message) => !passed.includes(message));
      passed.forEach((message) => state.server.send(message));
      return passed.length;
    },
    flow: () => {
      state.queued.forEach((message) => state.server.send(message));
      state.queued = null;
    },
  };
}

// The browser's answer to one storing of the draft can be kept back: set stallDraft, then call storeDraft().
async function stallableDraft(page) {
  const patched = [];
  await page.route(/\/Components\/RecipeForm[^/]*\.js/, async (route) => {
    const response = await route.fetch();
    const original = await response.text();
    // Nothing is stored by the stalled call, as when it is lost on its way.
    const body = original.replace('export function saveDraft(key, json) {', `export function saveDraft(key, json) {
      if (window.stallDraft) {
        window.stallDraft = false;
        return new Promise((done) => { window.storeDraft = done; });
      }`)
    .replace('export function followServer(form, component) {', (start) => `${start}
      window.formComponent = component;`);
    if (body !== original) patched.push(route.request().url());
    await route.fulfill({ response, body });
  });
  return patched;
}

// The stored draft is renewed, so the answer is asked for a form that the server knows.
const typed = (page, text) => expect.poll(() => page.evaluate(() => Object.values(sessionStorage).map((kept) => (kept.startsWith('{') ? JSON.parse(kept).Name : '')))).toContain(text);

test('typed text is replaced only after a yes, asked in the page', async ({ page }) => {
  const dialogs = [];
  await open(page);
  page.on('dialog', (dialog) => { dialogs.push(dialog.message()); dialog.dismiss(); });
  await link(page).fill(`${site}/slow`);
  await activate(button(page));
  await expect(button(page)).toHaveText('Завантажую…');
  await expect(button(page)).toBeFocused();
  await button(page).press('Enter'); // a second press does nothing; click() would wait for the button
  await name(page).fill('Моя');

  await expect(question(page)).toBeFocused();
  await expect(question(page)).toContainText('Замінити його даними зі сторінки recipes.example?');
  // Nothing is locked while the question waits.
  await name(page).fill('Моя назва');
  await activate(keep(page));
  await expect(question(page)).toHaveCount(0);
  await expect(button(page)).toBeFocused();
  await expect(name(page)).toHaveValue('Моя назва');
  await expect(filled(page)).toHaveCount(0);

  // A changed link and a save take the question back.
  await load(page, '/borshch');
  await expect(question(page)).toBeVisible();
  await link(page).fill(`${site}/x`);
  await expect(question(page)).toHaveCount(0);
  await load(page, '/borshch');
  await expect(question(page)).toBeVisible();
  await name(page).fill('');
  await page.getByLabel('Порції').fill('0');
  await activate(save(page));
  await expect(question(page)).toHaveCount(0);

  await load(page, '/borshch');
  await activate(replace(page));
  await expect(name(page)).toHaveValue(imported);
  await expect(filled(page)).toBeFocused();
  await expect(filled(page)).toContainText('Форму заповнено зі сторінки recipes.example.');
  await name(page).fill('Після імпорту');
  await expect(name(page)).toHaveValue('Після імпорту');
  expect(dialogs).toEqual([]);
});

test('a save pressed while the page replaces the text is not taken', async ({ page }) => {
  const server = await connection(page);
  await open(page);
  await name(page).fill('Моя назва');
  await typed(page, 'Моя назва');
  await load(page, '/borshch');
  await expect(question(page)).toBeVisible();

  server.hold();
  await activate(replace(page));
  await expect.poll(() => server.count()).toBeGreaterThan(0);
  await save(page).click(); // the browser locks the fields; the server is waiting for its answer
  await expect(name(page)).toBeDisabled();
  server.release();

  await expect(name(page)).toHaveValue(imported);
  await expect(name(page)).toBeEnabled();
  await expect(filled(page)).toBeFocused();
  await expect(page).toHaveURL(/\/recipes\/new$/);
});

test('a yes to the replacement locks the fields at the press', async ({ page }) => {
  const server = await connection(page);
  await open(page);
  await name(page).fill('Моя назва');
  await typed(page, 'Моя назва');
  await load(page, '/borshch');
  await expect(question(page)).toBeVisible();

  // A press that the server does not take: the link has changed, and the browser has not heard of it yet.
  server.hold();
  await link(page).fill(`${site}/x`);
  await expect.poll(() => server.count()).toBeGreaterThan(0);
  await activate(replace(page));
  await expect(name(page)).toBeDisabled();
  server.release();
  await expect(question(page)).toHaveCount(0);
  await expect(name(page)).toBeEnabled();
  await expect(name(page)).toHaveValue('Моя назва');

  await load(page, '/borshch');
  await expect(question(page)).toBeVisible();
  server.hold();
  await activate(replace(page));
  await expect(name(page)).toBeDisabled(); // the server's word has not arrived yet
  server.release();
  await expect(name(page)).toHaveValue(imported);
  await expect(name(page)).toBeEnabled();
  await expect(filled(page)).toBeFocused();
});

test('a save lost with the connection leaves no locked field', async ({ page }) => {
  const server = await connection(page);
  await open(page);
  await name(page).fill('Моя назва');
  await typed(page, 'Моя назва');

  server.lose();
  await save(page).click();
  await expect(name(page)).toBeDisabled();
  await server.drop();

  await expect(name(page)).toBeEnabled();
  await expect(name(page)).toHaveValue('Моя назва');
  await activate(save(page));
  await expect(page.getByRole('dialog', { name: 'Моя назва' })).toBeVisible();
});

test('a replacement lost with the connection opens the fields and asks again', async ({ page }) => {
  const server = await connection(page);
  await open(page);
  await name(page).fill('Моя назва');
  await typed(page, 'Моя назва');
  await load(page, '/borshch');
  await expect(question(page)).toBeVisible();

  server.hold();
  await activate(replace(page));
  await expect.poll(() => server.count()).toBeGreaterThan(0);
  await server.drop();

  await expect(question(page)).toBeVisible();
  await expect(name(page)).toBeEnabled();
  await expect(name(page)).toHaveValue('Моя назва');
  await activate(replace(page));
  await expect(name(page)).toHaveValue(imported);
  await expect(name(page)).toBeEnabled();
});

test('a replacement interrupted by a lost connection does not open the fields of a later save', async ({ page }) => {
  const server = await connection(page);
  const patched = await stallableDraft(page);
  await open(page);
  expect(patched).not.toEqual([]);
  await name(page).fill('Моя назва');
  await typed(page, 'Моя назва');
  await load(page, '/borshch');
  await expect(question(page)).toBeVisible();

  // The page is in the form, and the server waits for the browser to store it when the connection goes.
  await page.evaluate(() => { window.stallDraft = true; });
  await activate(replace(page));
  await expect.poll(() => page.evaluate(() => typeof window.storeDraft)).toBe('function');
  await server.drop();
  await expect(name(page)).toBeEnabled();
  await expect(name(page)).toHaveValue(imported);

  // Saved before the server has heard of the press; the old answer arrives first.
  server.queue();
  await save(page).click();
  await expect(name(page)).toBeDisabled();
  await page.evaluate(() => window.storeDraft());
  // A call made after the answer: its reply comes behind everything the server sent for the answer.
  const processed = page.evaluate(() => window.formComponent.invokeMethodAsync('RefusePaste', 'none'));
  await expect.poll(() => server.pass('EndInvokeJSFromDotNet')).toBeGreaterThan(0);
  await expect.poll(() => server.pass('RefusePaste')).toBeGreaterThan(0);
  await processed;
  await expect(name(page)).toBeDisabled();
  server.flow();
  await expect(page.getByRole('dialog', { name: imported })).toBeVisible();
});

test('the draft of a replacement interrupted by a lost connection is stored again', async ({ page }) => {
  const server = await connection(page);
  const patched = await stallableDraft(page);
  await open(page);
  expect(patched).not.toEqual([]);
  await name(page).fill('Моя назва');
  await typed(page, 'Моя назва');
  await load(page, '/borshch');
  await expect(question(page)).toBeVisible();

  await page.evaluate(() => { window.stallDraft = true; });
  await activate(replace(page));
  await expect.poll(() => page.evaluate(() => typeof window.storeDraft)).toBe('function');
  await server.drop();
  await expect(name(page)).toBeEnabled();
  await typed(page, imported);

  page.on('dialog', (dialog) => dialog.accept());
  await page.reload();
  await expect(name(page)).toHaveValue(imported);
});

test('a yes to a question that is no longer the current one replaces nothing', async ({ page }) => {
  const server = await connection(page);
  await open(page);
  await name(page).fill('Моя назва');
  await typed(page, 'Моя назва');
  await load(page, '/borshch');
  await expect(question(page)).toBeVisible();

  // The server asks about another page, and the browser still shows the first question.
  server.hold();
  await load(page, '/long');
  await activate(replace(page));
  await expect(name(page)).toBeDisabled();
  server.release();

  await expect(name(page)).toBeEnabled();
  await expect(name(page)).toHaveValue('Моя назва');
  await activate(replace(page));
  await expect(filled(page)).toContainText('Назву рецепта скорочено.');
});

test('every failure says why next to the button and leaves the form', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 568 });
  await open(page);
  await name(page).fill('Моя назва');
  const alert = page.getByRole('alert');
  for (const [path, text] of [
    ['/error/Robots', 'Сайт не дозволяє читати цю сторінку.'],
    ['/error/Timeout', 'Сайт не відповів вчасно.'],
    ['/no-recipe', 'На цій сторінці немає даних рецепта.'],
    ['/nothing', 'Такої сторінки немає. Перевір посилання.'],
  ]) {
    await load(page, path);
    await expect(alert).toHaveCount(1);
    await expect(alert).toContainText(`${text} Додай рецепт вручну нижче.`);
    await expect(alert).toBeInViewport({ ratio: 1 });
    await expect(name(page)).toHaveValue('Моя назва');
  }

  // Enter in the field imports too; the error goes with the next change of the link.
  await link(page).fill('recipes.example/borshch');
  await link(page).press('Enter');
  await expect(alert).toContainText('Це не схоже на посилання');
  await link(page).fill(site);
  await expect(alert).toHaveCount(0);
});

test('what a long page lost is said, and the limits of the form hold', async ({ page }) => {
  await open(page);
  await load(page, '/long');

  await expect(filled(page)).toBeFocused();
  for (const text of ['Назву рецепта скорочено.', 'Взято лише перші 100 інгредієнтів', 'Деякі кроки скорочено',
    'Взято лише перші 60 кроків', 'не вдалося прочитати']) {
    await expect(filled(page)).toContainText(text);
  }
  await expect(page.getByLabel('Інгредієнт 100: назва')).toHaveValue('Складник 100');
  await expect(page.getByLabel('Інгредієнт 101: назва')).toHaveCount(0);
});

test('saving or leaving while the page loads cancels the import', async ({ page }) => {
  await open(page);
  await link(page).fill(`${site}/slow`);
  await activate(button(page));
  await expect(button(page)).toHaveText('Завантажую…');
  await activate(page.getByRole('button', { name: 'Зберегти рецепт' }));
  await expect(page.getByText('Завантаження за посиланням скасовано.')).toBeVisible();
  await expect(button(page)).toHaveText('Заповнити з посилання');

  await activate(button(page));
  await expect(button(page)).toHaveText('Завантажую…');
  await page.getByRole('navigation', { name: 'Розділи' }).getByRole('link', { name: 'Збережені' }).click();
  await expect(page).toHaveURL(/\/saved$/);
  // Longer than the slow page takes: nothing of it arrives afterwards.
  await page.waitForTimeout(3500);
  await page.goto('/recipes/new');
  await expect(button(page)).toBeEnabled();
  await expect(name(page)).toHaveValue('');
});
