const { test, expect } = require('@playwright/test');
const os = require('os');
const path = require('path');
const { DatabaseSync } = require('node:sqlite');
const { register, activate } = require('./account');

// The server's own database, as playwright.config.js names it.
const database = process.env.BUYANDCOOK_DB_PATH || path.join(os.tmpdir(), 'buyandcook-e2e', 'buyandcook-e2e.db');
const query = (action) => {
  const db = new DatabaseSync(database);
  try {
    return action(db);
  } finally {
    db.close();
  }
};
const stored = (id) => query((db) => db.prepare('SELECT * FROM OwnRecipes WHERE Id = ?').get(id));

const field = (page, name) => page.getByRole('textbox', { name, exact: true });
const nameField = (page) => field(page, 'Назва рецепта');
const save = (page) => page.getByRole('button', { name: /^(Зберегти зміни|Зберігаю…)$/ });
const question = (page) => page.getByRole('alertdialog');
const fresh = (page) => page.getByRole('button', { name: 'Відкрити свіжу версію' });
const over = (page) => page.getByRole('button', { name: 'Зберегти поверх' });
const drafts = (page) => page.evaluate(() => Object.keys(sessionStorage)
  .filter((key) => key.startsWith('own-recipe-edit:')).map((key) => JSON.parse(sessionStorage.getItem(key))));
// The typed name is in the tab's storage, so the server knows of it too.
const kept = (page, name) => expect.poll(async () => (await drafts(page))[0]?.Name).toBe(name);

async function open(page, id) {
  await page.goto(`/recipes/${id}/edit`);
  await expect(nameField(page)).toBeEnabled();
}

// A new account with one recipe: a unit that the list does not have, a fraction and a time over an hour.
async function withRecipe(page) {
  page.setDefaultTimeout(10000);
  await register(page);
  await page.goto('/recipes/new');
  await expect(nameField(page)).toBeEnabled();
  const name = `Узвар ${Date.now()}`;
  await nameField(page).fill(name);
  await page.getByRole('textbox', { name: /^Вставити списком/ }).fill('Лемінці - 1,5 кг\n½ ч. л. солі\nКріп - 2');
  await activate(page.getByRole('button', { name: 'Додати з тексту' }));
  await page.getByRole('combobox', { name: 'Інгредієнт 3: одиниця' }).selectOption('інша');
  await field(page, 'Інгредієнт 3: своя одиниця').fill('в’язка');
  await field(page, 'Крок 1').fill('Звари. '.repeat(250).trim());
  await field(page, 'Порції').fill('4');
  await field(page, 'Час: години').fill('1');
  await field(page, 'Час: хвилини').fill('5');
  await page.getByRole('button', { name: 'Зберегти рецепт' }).click();
  const panel = page.getByRole('dialog', { name });
  await expect(panel).toBeVisible();
  const id = new URL(page.url()).searchParams.get('recipe');
  return { id, name, panel };
}

test('the panel leads to the form, and a change is stored and shown', async ({ page }) => {
  const { id, name, panel } = await withRecipe(page);
  await panel.getByRole('link', { name: 'Редагувати' }).click();
  await expect(page).toHaveURL(new RegExp(`/recipes/${id}/edit$`));
  await expect(page).toHaveTitle('Редагувати рецепт · BuyAndCook');
  await expect(nameField(page)).toBeEnabled();
  await expect(page.locator('dialog[open]')).toHaveCount(0);
  await expect(page.getByLabel('Посилання на рецепт')).toHaveCount(0);
  await expect(nameField(page)).toHaveValue(name);
  await expect(field(page, 'Інгредієнт 1: кількість')).toHaveValue('1,5');
  await expect(field(page, 'Інгредієнт 3: своя одиниця')).toHaveValue('в’язка');
  await expect(field(page, 'Час: хвилини')).toHaveValue('5');

  await nameField(page).fill(`${name} новий`);
  await field(page, 'Крок 1').fill('Наріж і подай.');
  await save(page).click();
  const changed = page.getByRole('dialog', { name: `${name} новий` });
  await expect(changed).toContainText('Наріж і подай.');
  await expect(changed.getByRole('status').filter({ hasText: 'Рецепт збережено' })).toBeVisible();
  expect(stored(id).Name).toBe(`${name} новий`);
  expect(await drafts(page)).toEqual([]);
  await expect(page.getByTestId('recipe-card').filter({ hasText: name })).toHaveCount(1);
});

test('a save with nothing changed changes nothing, and leaving then asks nothing', async ({ page }) => {
  const { id, name } = await withRecipe(page);
  const before = stored(id);

  await open(page, id);
  await page.getByRole('link', { name: 'Рецепти', exact: true }).filter({ visible: true }).click();
  await expect(page).toHaveURL((url) => url.pathname === '/');

  await open(page, id);
  // A change taken back is no change.
  await field(page, 'Порції').fill('9');
  await expect.poll(async () => (await drafts(page))[0]?.Servings).toBe('9');
  await field(page, 'Порції').fill('4');
  await expect.poll(() => drafts(page)).toEqual([]);
  await save(page).click();
  await expect(page.getByRole('dialog', { name })).toBeVisible();
  expect(stored(id)).toEqual(before);

  await open(page, id);
  await nameField(page).fill('Інша назва');
  await kept(page, 'Інша назва');
  await page.getByRole('link', { name: 'Рецепти', exact: true }).filter({ visible: true }).click();
  await expect(question(page)).toContainText('Покинути сторінку? Зміни не збережуться.');
  await question(page).getByRole('button', { name: 'Залишитися' }).click();
  await expect(question(page)).toHaveCount(0);
  await expect(nameField(page)).toHaveValue('Інша назва');
});

test('a reload keeps the typed text, apart from the draft of a new recipe', async ({ page }) => {
  const { id, name } = await withRecipe(page);
  page.on('dialog', (dialog) => dialog.accept());
  await open(page, id);
  await field(page, 'Крок 1').fill('Не збережене.');
  await expect.poll(async () => (await drafts(page))[0]?.Steps[0].Text).toBe('Не збережене.');
  await page.reload();
  await expect(field(page, 'Крок 1')).toHaveValue('Не збережене.');
  await expect(nameField(page)).toHaveValue(name);
  await expect(page.getByText('Повернули те, що було набрано раніше.')).toBeVisible();

  await page.goto('/recipes/new');
  await expect(nameField(page)).toBeEnabled();
  await expect(nameField(page)).toHaveValue('');
  await expect(field(page, 'Крок 1')).toHaveValue('');
});

test('a lost connection keeps the typed text and leaves no locked field', async ({ page }) => {
  const { id } = await withRecipe(page);
  const state = { deaf: false, socket: null };
  await page.routeWebSocket(/_blazor/, (ws) => {
    state.socket = ws;
    state.deaf = false;
    const server = ws.connectToServer();
    ws.onMessage((message) => { if (!state.deaf) server.send(message); });
    server.onMessage((message) => ws.send(message));
  });
  await open(page, id);
  await nameField(page).fill('Набране');
  await kept(page, 'Набране');
  state.deaf = true;
  await save(page).click();
  await expect(nameField(page)).toBeDisabled();
  await state.socket.close();

  await expect(nameField(page)).toBeEnabled();
  await expect(nameField(page)).toHaveValue('Набране');
  await activate(save(page));
  await expect(page.getByRole('dialog', { name: 'Набране' })).toBeVisible();
});

// Two tabs of one person: the first saves while the second holds typed text.
async function conflict(page, prepare) {
  const recipe = await withRecipe(page);
  await open(page, recipe.id);
  const other = await page.context().newPage();
  other.setDefaultTimeout(10000);
  await prepare?.(other);
  await open(other, recipe.id);
  await nameField(page).fill(`${recipe.name} з першої`);
  await save(page).click();
  await expect(page.getByRole('dialog', { name: `${recipe.name} з першої` })).toBeVisible();

  await nameField(other).fill(`${recipe.name} з другої`);
  await activate(save(other));
  await expect(question(other)).toBeFocused();
  await expect(question(other)).toContainText('Рецепт змінили');
  await expect(nameField(other)).toHaveValue(`${recipe.name} з другої`);
  await expect(nameField(other)).toBeEnabled();
  expect(stored(recipe.id).Name).toBe(`${recipe.name} з першої`);
  return { ...recipe, other };
}

test('a change made meanwhile: the fresh version drops the typed text', async ({ page }) => {
  const { id, name, other } = await conflict(page);
  // The main button asks again: it never overwrites.
  await activate(save(other));
  await expect(question(other)).toBeFocused();
  expect(stored(id).Name).toBe(`${name} з першої`);

  await activate(fresh(other));
  await expect(nameField(other)).toHaveValue(`${name} з першої`);
  await expect(nameField(other)).toBeFocused();
  await expect(question(other)).toHaveCount(0);
  expect(await drafts(other)).toEqual([]);
  // And the form saves from the new version.
  await field(other, 'Порції').fill('2');
  await save(other).click();
  await expect(other.getByRole('dialog', { name: `${name} з першої` })).toBeVisible();
  expect(stored(id).Servings).toBe(2);
});

test('a fresh version interrupted by a lost connection does not open the fields of a later save', async ({ page }) => {
  const state = { queued: null, socket: null, server: null };
  const patched = [];
  const { id, name, other } = await conflict(page, async (tab) => {
    await tab.routeWebSocket(/_blazor/, (ws) => {
      state.socket = ws;
      state.queued = null;
      const server = (state.server = ws.connectToServer());
      ws.onMessage((message) => (state.queued ? state.queued.push(message) : server.send(message)));
      server.onMessage((message) => ws.send(message));
    });
    // The browser's answer to one clearing of the draft can be kept back.
    await tab.route(/\/Components\/RecipeForm[^/]*\.js/, async (route) => {
      const response = await route.fetch();
      const original = await response.text();
      const body = original.replace('export function clearDraft(key) {', `export function clearDraft(key) {
        if (window.stallDraft) {
          window.stallDraft = false;
          sessionStorage.removeItem(key);
          return new Promise((done) => { window.clearedDraft = done; });
        }`)
        .replace('export function followServer(form, component) {', (start) => `${start}
        window.formComponent = component;`);
      if (body !== original) patched.push(route.request().url());
      await route.fulfill({ response, body });
    });
  });
  expect(patched).not.toEqual([]);

  // The fresh version is in the form, and the server waits for the browser when the connection goes.
  await other.evaluate(() => { window.stallDraft = true; });
  await activate(fresh(other));
  await expect.poll(() => other.evaluate(() => typeof window.clearedDraft)).toBe('function');
  await state.socket.close();
  await expect(nameField(other)).toBeEnabled();
  await expect(nameField(other)).toHaveValue(`${name} з першої`);

  // Saved before the server has heard of the press; the old answer arrives first.
  state.queued = [];
  await save(other).click();
  await expect(nameField(other)).toBeDisabled();
  await other.evaluate(() => window.clearedDraft());
  // A call made after the answer: its reply comes behind everything the server sent for the answer.
  const processed = other.evaluate(() => window.formComponent.invokeMethodAsync('RefusePaste', 'none'));
  for (const text of ['EndInvokeJSFromDotNet', 'RefusePaste']) {
    await expect.poll(() => state.queued.some((message) => message.includes(text))).toBe(true);
    const passed = state.queued.filter((message) => message.includes(text));
    state.queued = state.queued.filter((message) => !passed.includes(message));
    passed.forEach((message) => state.server.send(message));
  }
  await processed;
  await expect(nameField(other)).toBeDisabled();
  state.queued.forEach((message) => state.server.send(message));
  state.queued = null;
  await expect(other.getByRole('dialog', { name: `${name} з першої` })).toBeVisible();
  expect(stored(id).Name).toBe(`${name} з першої`);
});

test('a change made meanwhile: saving over it takes one press of its own', async ({ page }) => {
  const { id, name, other } = await conflict(page);
  await over(other).dblclick();
  await expect(other.getByRole('dialog', { name: `${name} з другої` })).toBeVisible();
  expect(stored(id).Name).toBe(`${name} з другої`);
});

// SignalR may put several messages in one frame, each after its length (a varint).
function* messages(frame) {
  for (let start = 0, end; start < frame.length; start = end) {
    let at = start, length = 0, shift = 0, byte;
    do {
      byte = frame[at++];
      length |= (byte & 127) << shift;
      shift += 7;
    } while (byte & 128);
    end = at + length;
    yield frame.subarray(start, end);
  }
}

test('a second change before the answer is asked about anew, not overwritten', async ({ page }) => {
  // What the server draws can be kept from the second tab: its question then stays on the screen.
  const held = [];
  let holding = false;
  let socket;
  const { id, name, other } = await conflict(page, (tab) => tab.routeWebSocket(/_blazor/, (ws) => {
    socket = ws;
    ws.connectToServer().onMessage((message) => {
      if (!holding || typeof message === 'string') return ws.send(message);
      // Only the drawing is held: a browser call in the same frame must arrive, or the server waits for its answer.
      for (const part of messages(message)) {
        if (part.includes('JS.RenderBatch')) held.push(part);
        else ws.send(part);
      }
    });
  }));
  query((db) => db.prepare('UPDATE OwnRecipes SET Name = ? WHERE Id = ?').run(`${name} з телефону`, id));

  holding = true;
  await activate(save(other));
  await expect.poll(() => held.length).toBeGreaterThan(0);
  // The server has answered this press and opened the fields; the question on the screen is the earlier one.
  await expect(nameField(other)).toBeEnabled();
  await activate(over(other));
  await expect(nameField(other)).toBeEnabled();
  expect(stored(id).Name).toBe(`${name} з телефону`);

  holding = false;
  held.forEach((message) => socket.send(message));
  await expect(question(other)).toBeFocused();
  await activate(over(other));
  await expect(other.getByRole('dialog', { name: `${name} з другої` })).toBeVisible();
  expect(stored(id).Name).toBe(`${name} з другої`);
});

test('a draft restored over a changed recipe asks before it overwrites', async ({ page }) => {
  const { id, name } = await withRecipe(page);
  page.on('dialog', (dialog) => dialog.accept());
  await open(page, id);
  await field(page, 'Порції').fill('7');
  await expect.poll(async () => (await drafts(page))[0]?.Servings).toBe('7');
  query((db) => db.prepare('UPDATE OwnRecipes SET Name = ? WHERE Id = ?').run(`${name} з телефону`, id));

  await page.reload();
  await expect(field(page, 'Порції')).toHaveValue('7');
  await expect(nameField(page)).toHaveValue(name);
  await save(page).click();
  await expect(question(page)).toBeVisible();
  expect([stored(id).Name, stored(id).Servings]).toEqual([`${name} з телефону`, 4]);
});

test('a recipe deleted meanwhile is said, at 320px, and the text stays', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 568 });
  const { id } = await withRecipe(page);
  await open(page, id);
  await nameField(page).fill('Моя правка');
  query((db) => db.prepare('DELETE FROM OwnRecipes WHERE Id = ?').run(id));
  await activate(save(page));
  const alert = page.getByRole('alert');
  await expect(alert).toContainText('Цього рецепта вже немає');
  await expect(alert).toBeInViewport({ ratio: 1 });
  await expect(save(page)).toBeFocused();
  await expect(nameField(page)).toHaveValue('Моя правка');
  await expect(nameField(page)).toBeEnabled();
});

test('another person sees no difference between a foreign recipe and a missing one', async ({ page, browser }) => {
  const { id, name } = await withRecipe(page);
  const context = await browser.newContext();
  const stranger = await context.newPage();
  await register(stranger);
  const seen = [];
  for (const address of [id, 'own-00000000000000000000000000000000']) {
    const response = await stranger.goto(`/recipes/${address}/edit`);
    expect(response.status()).toBe(404);
    await expect(stranger.getByRole('heading', { level: 1 })).toHaveText('Такої сторінки немає');
    await expect(stranger.locator('body')).not.toContainText(name);
    seen.push(await stranger.locator('main').innerText());
  }
  expect(seen[0]).toBe(seen[1]);
  await context.close();
});

test('errors are shown as when adding, and go when corrected', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 568 });
  const { id, name } = await withRecipe(page);
  const before = stored(id);
  await open(page, id);
  await nameField(page).fill('');
  await field(page, 'Інгредієнт 1: кількість').fill('трохи');
  await activate(save(page));
  await expect(nameField(page)).toBeFocused();
  await expect(nameField(page)).toBeInViewport();
  await expect(nameField(page)).toHaveAccessibleDescription('Напиши назву рецепта.');
  await expect(page.getByRole('alert')).toContainText('помилок: 2');
  expect(stored(id)).toEqual(before);

  await nameField(page).fill(name);
  await expect(nameField(page)).not.toHaveAttribute('aria-invalid', /.*/);
  await field(page, 'Інгредієнт 1: кількість').fill('2');
  await expect(page.getByRole('alert')).toHaveCount(0);
  expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0);
  await activate(save(page));
  await expect(page.getByRole('dialog', { name })).toContainText('2 кг');
});

test('a conflict found while the question about leaving is open is shown after a stay, at 320px', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 568 });
  // "stored": the browser has replied to the last storing of the draft.
  const state = { holding: false, held: null, stored: false };
  await page.routeWebSocket(/_blazor/, (ws) => {
    const server = ws.connectToServer();
    let storing = false;
    ws.onMessage((message) => {
      const reply = message.includes('EndInvokeJSFromDotNet');
      if (reply && storing) {
        storing = false;
        state.stored = true;
      }
      if (!state.holding || !reply) return server.send(message);
      state.holding = false;
      state.held = () => server.send(message);
    });
    server.onMessage((message) => {
      if (message.includes('saveDraft')) {
        storing = true;
        state.stored = false;
      }
      ws.send(message);
    });
  });
  const { id, name } = await withRecipe(page);
  await open(page, id);
  await nameField(page).fill(`${name} тут`);
  await kept(page, `${name} тут`);
  // The server has the reply of that storing: the next one is the save's.
  await expect.poll(() => state.stored).toBe(true);
  query((db) => db.prepare('UPDATE OwnRecipes SET Name = ? WHERE Id = ?').run(`${name} з телефону`, id));

  state.holding = true;
  await activate(save(page));
  await expect.poll(() => Boolean(state.held)).toBe(true);
  await page.evaluate(() => Blazor.navigateTo('/saved'));
  const leaving = page.getByRole('alertdialog').filter({ hasText: 'Покинути сторінку?' });
  await expect(leaving).toBeFocused();
  state.held();
  const conflicted = page.locator('#f-conflict');
  await expect(conflicted).toHaveCount(1);
  // The save is over, so the server has chosen where the focus goes. A call to move it would reach the
  // browser before anything that follows the press below: the server handles the messages in order.
  await expect(page.locator('#f-save')).toHaveText('Зберегти зміни');
  await expect(leaving).toBeFocused();
  await page.evaluate(() => window.scrollTo(0, 0));
  await activate(leaving.getByRole('button', { name: 'Залишитися' }));

  await expect(conflicted).toBeFocused();
  await expect(conflicted).toBeInViewport();
});
