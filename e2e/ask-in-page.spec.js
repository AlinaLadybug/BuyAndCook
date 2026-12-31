const { test, expect } = require('@playwright/test');
const os = require('os');
const path = require('path');
const { DatabaseSync } = require('node:sqlite');
const { register, activate, pastRepeat } = require('./account');

// The server's own database, as playwright.config.js names it.
const database = process.env.BUYANDCOOK_DB_PATH || path.join(os.tmpdir(), 'buyandcook-e2e', 'buyandcook-e2e.db');
const sql = (action) => {
  const db = new DatabaseSync(database);
  try {
    return action(db);
  } finally {
    db.close();
  }
};
const count = (name) => sql((db) => db.prepare('SELECT COUNT(*) AS n FROM OwnRecipes WHERE Name = ?').get(name).n);

const nameField = (page) => page.getByRole('textbox', { name: 'Назва рецепта', exact: true });
const question = (page) => page.getByRole('alertdialog');
const answer = (page, name) => question(page).getByRole('button', { name, exact: true });
const recipesLink = (page) => page.getByRole('link', { name: 'Рецепти', exact: true }).filter({ visible: true });
const remove = (page) => page.getByRole('button', { name: 'Видалити рецепт' });
const ready = (page) => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
const at = (page, pathname) => expect(page).toHaveURL((url) => url.pathname === pathname);
// Not page.goBack(): the address is put back while the question waits.
const back = (page) => page.evaluate(() => history.back());
// The page's clock stands still, so that two presses are close in time on a machine of any speed.
const freeze = async (page) => page.clock.pauseAt(await page.evaluate(() => Date.now()) + 1000);

// The connection to the server, which can be dropped; the browser connects again by itself.
async function connection(page) {
  const state = { sockets: 0, socket: null };
  await page.routeWebSocket(/_blazor/, (ws) => {
    state.sockets++;
    state.socket = ws;
    const server = ws.connectToServer();
    ws.onMessage((message) => server.send(message));
    server.onMessage((message) => ws.send(message));
  });
  return async () => {
    const before = state.sockets;
    await state.socket.close();
    await expect.poll(() => state.sockets).toBeGreaterThan(before);
    await expect(page.locator('#components-reconnect-modal')).toBeHidden();
  };
}

// SignalR may put several messages in one frame, each after its length (a varint).
function* messages(frame) {
  for (let from = 0, end; from < frame.length; from = end) {
    let at = from, length = 0, shift = 0, byte;
    do {
      byte = frame[at++];
      length |= (byte & 127) << shift;
      shift += 7;
    } while (byte & 128);
    end = at + length;
    yield frame.subarray(from, end);
  }
}

// The connection with faults on demand: the browser's messages lost or its replies kept back, the server's dropped.
async function faulty(page) {
  const state = { deaf: false, holding: false, held: [], lose: null, seen: [], sockets: 0 };
  await page.routeWebSocket(/_blazor/, (ws) => {
    state.sockets++;
    state.socket = ws;
    state.deaf = false;
    const server = ws.connectToServer();
    ws.onMessage((message) => {
      if (state.deaf) return;
      if (state.holding && message.includes('EndInvokeJSFromDotNet')) return state.held.push(() => server.send(message));
      server.send(message);
    });
    server.onMessage((message) => {
      if (typeof message === 'string') return ws.send(message);
      for (const part of messages(message)) {
        state.seen.push(part.toString('latin1'));
        if (state.lose && part.includes('JS.BeginInvokeJS') && part.includes(state.lose)) state.lose = null;
        else ws.send(part);
      }
    });
  });
  state.drop = async () => {
    const before = state.sockets;
    await state.socket.close();
    await expect.poll(() => state.sockets).toBeGreaterThan(before);
    await expect(page.locator('#components-reconnect-modal')).toBeHidden();
  };
  return state;
}

async function start(page) {
  page.setDefaultTimeout(10000);
  await register(page);
}

// Reached inside the app from "/" through "/saved", so that Back is the app's to handle.
async function typedForm(page, text = 'Набране') {
  await page.goto('/');
  await ready(page);
  for (const address of ['/saved', '/recipes/new']) {
    await page.evaluate((to) => Blazor.navigateTo(to), address);
    await at(page, address);
  }
  await expect(nameField(page)).toBeEnabled();
  await nameField(page).fill(text);
  await expect.poll(() => page.evaluate(() => Object.values(sessionStorage).join())).toContain('SubmissionId');
}

async function ownRecipe(page, name, lines = 'Крупа - 1 кг') {
  await page.goto('/recipes/new');
  await expect(nameField(page)).toBeEnabled();
  await nameField(page).fill(name);
  await page.getByRole('textbox', { name: /^Вставити списком/ }).fill(lines);
  await activate(page.getByRole('button', { name: 'Додати з тексту' }));
  await activate(page.getByRole('button', { name: 'Зберегти рецепт' }));
  await expect(page.getByRole('dialog', { name })).toBeVisible();
}

// Whole inside the screen, with no sideways scrolling.
async function fits(page) {
  expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0);
  // Less than a pixel may be lost to rounding.
  await expect(question(page)).toBeInViewport({ ratio: 0.99 });
  expect(await question(page).evaluate((el) => el.scrollWidth - el.clientWidth)).toBeLessThanOrEqual(0);
}

test('the answer about leaving works after the connection was dropped', async ({ page }) => {
  const drop = await connection(page);
  await start(page);
  await typedForm(page);

  await activate(recipesLink(page));
  await expect(question(page)).toBeVisible();
  await drop();
  await activate(answer(page, 'Залишитися'));
  await expect(question(page)).toHaveCount(0);
  await at(page, '/recipes/new');
  await expect(nameField(page)).toHaveValue('Набране');

  // Back waits in the browser too.
  await back(page);
  await expect(question(page)).toBeVisible();
  await drop();
  await activate(answer(page, 'Покинути'));
  await at(page, '/saved');
});

test('the answer about deleting works after the connection was dropped', async ({ page }) => {
  const drop = await connection(page);
  await start(page);
  const name = `Зникне ${Date.now()}`;
  await ownRecipe(page, name);

  await activate(remove(page));
  await expect(question(page)).toBeFocused();
  await drop();
  await pastRepeat(page);
  await activate(answer(page, 'Залишити'));
  await expect(question(page)).toHaveCount(0);
  expect(count(name)).toBe(1);

  await pastRepeat(page);
  await activate(remove(page));
  await expect(question(page)).toBeVisible();
  await drop();
  await pastRepeat(page);
  await activate(answer(page, 'Видалити'));
  await expect(page.getByRole('status').filter({ hasText: 'Рецепт видалено' })).toBeVisible();
  expect(count(name)).toBe(0);
});

test('Back then stay changes nothing, Back then leave goes to the previous page', async ({ page }) => {
  await start(page);
  await typedForm(page);
  const history = () => page.evaluate(() => window.history.length);
  const length = await history();

  await back(page);
  await expect(question(page)).toContainText('Набраний рецепт не збережеться.');
  await activate(answer(page, 'Залишитися'));
  await expect(question(page)).toHaveCount(0);
  await at(page, '/recipes/new');
  await expect(nameField(page)).toHaveValue('Набране');
  expect(await history()).toBe(length);

  await back(page);
  await activate(answer(page, 'Покинути'));
  await at(page, '/saved');
  expect(await history()).toBe(length);
  await page.goForward();
  await at(page, '/recipes/new');
  // Left for good: nothing is brought back, and nothing is asked on the way out.
  await expect(nameField(page)).toBeEnabled();
  await expect(nameField(page)).toHaveValue('');
  await page.goBack();
  await at(page, '/saved');
  await page.goBack();
  await at(page, '/');
  await expect(question(page)).toHaveCount(0);
});

test('Back pressed again while asked leaves one question, which still works', async ({ page }) => {
  await start(page);
  await typedForm(page);

  const twice = async () => {
    await back(page);
    await expect(question(page)).toBeVisible();
    await back(page);
    // Long enough for the second one to have taken the question over.
    await page.waitForTimeout(1000);
    await expect(question(page)).toBeVisible();
    await at(page, '/recipes/new');
  };
  await twice();
  await activate(answer(page, 'Залишитися'));
  await expect(question(page)).toHaveCount(0);
  await at(page, '/recipes/new');
  await expect(nameField(page)).toHaveValue('Набране');

  await twice();
  await activate(answer(page, 'Покинути'));
  await at(page, '/saved');
  await page.goBack();
  await at(page, '/');
});

test('Escape means stay, and staying gives the focus back', async ({ page }) => {
  await start(page);
  await typedForm(page);
  await nameField(page).focus();

  // Twice with nothing between: Chrome treats a second Escape in a row differently.
  for (let attempt = 0; attempt < 2; attempt++) {
    await back(page);
    await expect(question(page)).toBeFocused();
    await page.keyboard.press('Escape');
    await expect(question(page)).toHaveCount(0);
    await expect(nameField(page)).toBeFocused();
    await at(page, '/recipes/new');
  }

  // Enter on the question itself answers nothing.
  await recipesLink(page).press('Enter');
  await expect(question(page)).toBeFocused();
  await page.keyboard.press('Enter');
  await page.waitForTimeout(500);
  await expect(question(page)).toBeVisible();
  await answer(page, 'Залишитися').press('Enter');
  await expect(question(page)).toHaveCount(0);
  await expect(recipesLink(page)).toBeFocused();
});

test('a save that ends while the question is open is not lost and leaves no question', async ({ page }) => {
  // The browser's answer to the save's first call is kept back: the save is then under way for as long as wanted.
  let armed = false;
  let release;
  await page.routeWebSocket(/_blazor/, (ws) => {
    const server = ws.connectToServer();
    ws.onMessage((message) => {
      if (!armed || !message.includes('EndInvokeJSFromDotNet')) return server.send(message);
      armed = false;
      release = () => server.send(message);
    });
    server.onMessage((message) => ws.send(message));
  });
  await start(page);
  const name = `Встиг ${Date.now()}`;
  await typedForm(page, name);
  armed = true;
  await activate(page.getByRole('button', { name: 'Зберегти рецепт' }));
  await expect.poll(() => Boolean(release)).toBe(true);
  await back(page);
  await expect(question(page)).toBeVisible();
  expect(count(name)).toBe(0);
  release();

  await expect(page.getByRole('dialog', { name })).toBeVisible();
  await expect(question(page)).toHaveCount(0);
  await at(page, '/');
  expect(count(name)).toBe(1);
});

test('the delete question: focus, double presses, Escape', async ({ page }) => {
  await start(page);
  const name = `Двічі ${Date.now()}`;
  await ownRecipe(page, name);
  const panel = page.getByRole('dialog', { name });

  await remove(page).dblclick();
  await expect(question(page)).toBeFocused();
  await expect(remove(page)).toHaveAttribute('aria-disabled', 'true');
  await pastRepeat(page);
  await expect(question(page)).toBeVisible();
  expect(count(name)).toBe(1);

  await answer(page, 'Залишити').dblclick();
  await expect(question(page)).toHaveCount(0);
  await expect(remove(page)).toBeFocused();
  await expect(remove(page)).not.toHaveAttribute('aria-disabled');
  await pastRepeat(page);

  await activate(remove(page));
  await expect(question(page)).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(panel).toBeHidden();
  expect(count(name)).toBe(1);
  // A reopened panel asks nothing.
  await pastRepeat(page);
  await page.getByTestId('recipe-card').filter({ hasText: name }).getByRole('button').first().click();
  await expect(remove(page)).toBeVisible();
  await expect(question(page)).toHaveCount(0);

  await activate(remove(page));
  await pastRepeat(page);
  await answer(page, 'Видалити').dblclick();
  await expect(page.getByRole('status').filter({ hasText: 'Рецепт видалено' })).toBeVisible();
  expect(count(name)).toBe(0);
});

test('a second press after keeping the recipe leaves the focus on the delete button', async ({ page }) => {
  await page.clock.install();
  await start(page);
  await ownRecipe(page, `Фокус ${Date.now()}`);
  await activate(remove(page));
  await expect(question(page)).toBeFocused();
  await pastRepeat(page);
  const box = await answer(page, 'Залишити').boundingBox();
  const point = [box.x + box.width / 2, box.y + box.height / 2];

  await freeze(page);
  await page.mouse.click(...point);
  await expect(question(page)).toHaveCount(0);
  await expect(remove(page)).toBeFocused();
  // The server has already answered: a press on what is now there would take the focus.
  await page.mouse.click(...point);
  await expect(remove(page)).toBeFocused();
});

test('a second press on the yes does not reach the page behind the closed panel', async ({ page }) => {
  await start(page);
  const name = `Позаду ${Date.now()}`;
  await ownRecipe(page, name);
  await activate(remove(page));
  await expect(question(page)).toBeFocused();
  await pastRepeat(page);
  const box = await answer(page, 'Видалити').boundingBox();
  const point = [box.x + box.width / 2, box.y + box.height / 2];
  await page.evaluate(() => { window.clicks = 0; document.addEventListener('click', () => window.clicks++); });

  await page.mouse.click(...point);
  await expect(page.getByRole('dialog', { name })).toBeHidden();
  await page.mouse.click(...point);
  expect(await page.evaluate(() => window.clicks)).toBe(1);
});

for (const width of [320, 360, 768, 1440]) {
  test(`both questions fit at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 640 });
    await start(page);
    await ownRecipe(page, 'Дуже довга назва рецепта Найсмачнішийвсвітіборщзпампушками',
      Array.from({ length: 30 }, (_, i) => `Продукт ${i} - 1 кг`).join('\n'));
    await remove(page).scrollIntoViewIfNeeded();
    await activate(remove(page));
    await expect(question(page)).toBeFocused();
    await fits(page);
    await page.screenshot({ path: test.info().outputPath(`delete-${width}.png`) });

    await typedForm(page);
    await activate(recipesLink(page));
    await expect(question(page)).toBeVisible();
    await fits(page);
    await page.screenshot({ path: test.info().outputPath(`leave-${width}.png`) });
  });
}

test('a yes to deleting never reaches the recipe opened meanwhile', async ({ page }) => {
  const line = await faulty(page);
  await start(page);
  const first = `Перший ${Date.now()}`;
  const second = `Другий ${Date.now()}`;
  await ownRecipe(page, second);
  await ownRecipe(page, first);
  await activate(remove(page));
  await expect(question(page)).toBeFocused();

  // The browser's replies are late: the focus one, and the closed panel's.
  await pastRepeat(page);
  line.holding = true;
  await activate(answer(page, 'Видалити'));
  await expect.poll(() => line.held.length).toBeGreaterThan(0);
  const panel = page.getByRole('dialog', { name: first });
  if (await panel.isVisible()) await page.keyboard.press('Escape');
  await expect(panel).toBeHidden();
  await pastRepeat(page);
  await activate(page.getByTestId('recipe-card').filter({ hasText: second }).getByRole('button').first());
  await expect(page.getByRole('dialog', { name: second })).toBeVisible();
  line.holding = false;
  line.held.forEach((send) => send());

  await expect.poll(() => count(first)).toBe(0);
  await page.waitForTimeout(1000);
  expect(count(second)).toBe(1);
  await expect(page.getByRole('dialog', { name: second })).toBeVisible();
});

test('an answer given before the question is acknowledged leaves the page working', async ({ page }) => {
  // The browser's "drawn" is kept back: the server moves the focus only after it.
  let holding = false;
  const held = [];
  await page.routeWebSocket(/_blazor/, (ws) => {
    const server = ws.connectToServer();
    ws.onMessage((message) => {
      if (holding && message.includes('OnRenderCompleted')) return held.push(() => server.send(message));
      server.send(message);
    });
    server.onMessage((message) => ws.send(message));
  });
  await start(page);
  const name = `Швидкий ${Date.now()}`;
  await ownRecipe(page, name);
  // Nothing of the save is still on its way.
  await page.waitForTimeout(500);

  holding = true;
  await activate(remove(page));
  await pastRepeat(page);
  await activate(answer(page, 'Залишити'));
  await expect(question(page)).toHaveCount(0);
  holding = false;
  held.splice(0).forEach((send) => send());

  // Longer than pastRepeat: the press below is a new one.
  await page.waitForTimeout(1000);
  await expect(page.locator('#blazor-error-ui')).toBeHidden();
  await activate(remove(page));
  await expect(question(page)).toBeVisible();
});

test.describe('on a phone', () => {
  test.use({ viewport: { width: 360, height: 640 }, hasTouch: true });

  // A long recipe scrolled to its end, under a clock that can be stopped.
  async function longRecipe(page) {
    await page.clock.install();
    await start(page);
    const name = `Тап ${Date.now()}`;
    await ownRecipe(page, name, Array.from({ length: 30 }, (_, i) => `Продукт ${i} - 1 кг`).join('\n'));
    await page.locator('.ui-recipe-panel .ui-panel-scroll').evaluate((el) => el.scrollTo(0, el.scrollHeight));
    return name;
  }
  const under = (page, point) => page.evaluate(([x, y]) => document.elementFromPoint(x, y).textContent.trim(), point);

  test('a double tap on delete does not answer the question', async ({ page }) => {
    const name = await longRecipe(page);
    const box = await remove(page).boundingBox();
    const point = [box.x + 60, box.y + box.height / 2];

    await freeze(page);
    await page.touchscreen.tap(...point);
    await expect(question(page)).toBeFocused();
    // The premise: the yes is now under the finger. WebKit may scroll to the question after it has the focus.
    await expect.poll(() => under(page, point)).toBe('Видалити');
    await page.touchscreen.tap(...point);
    await page.waitForTimeout(1000);
    expect(count(name)).toBe(1);
    await expect(question(page)).toBeVisible();

    // A tap of its own answers.
    await page.clock.runFor(600);
    await page.touchscreen.tap(...point);
    await expect.poll(() => count(name)).toBe(0);
  });

  test('a double tap on keeping the recipe does not ask again', async ({ page }) => {
    await longRecipe(page);
    await remove(page).tap();
    await expect(question(page)).toBeFocused();
    // Where both buttons pass: «Залишити» now, «Видалити рецепт» once the question is gone.
    const keep = await answer(page, 'Залишити').boundingBox();
    const point = [keep.x + 20, keep.y + keep.height / 2];

    await freeze(page);
    await page.touchscreen.tap(...point);
    await expect(question(page)).toHaveCount(0);
    expect(await under(page, point)).toBe('Видалити рецепт');
    await page.touchscreen.tap(...point);
    await page.waitForTimeout(1000);
    await expect(question(page)).toHaveCount(0);
  });
});

test('leaving does not wait for the browser to say that the draft is cleared', async ({ page }) => {
  const line = await faulty(page);
  await start(page);
  await typedForm(page);
  await activate(recipesLink(page));
  await expect(question(page)).toBeFocused();

  line.holding = true;
  await activate(answer(page, 'Покинути'));
  await at(page, '/');
  await expect.poll(() => page.evaluate(() => Object.keys(sessionStorage).filter((key) => key.startsWith('own-recipe:')))).toEqual([]);
  line.holding = false;
  line.held.forEach((send) => send());
});

test('an answer works when the reply to the showing of the question was lost', async ({ page }) => {
  const line = await faulty(page);
  await start(page);
  await typedForm(page);
  for (const [button, pathname] of [['Залишитися', '/recipes/new'], ['Покинути', '/']]) {
    line.holding = true;
    await activate(recipesLink(page));
    await expect.poll(() => line.held.length).toBeGreaterThan(0);
    // Never delivered.
    line.holding = false;
    line.held = [];
    await line.drop();
    await expect(question(page)).toBeVisible();
    await activate(answer(page, button));
    await expect(question(page)).toHaveCount(0);
    await at(page, pathname);
  }
});

test('an Escape lost with the connection counts as stay', async ({ page }) => {
  const line = await faulty(page);
  await start(page);
  await typedForm(page);
  await back(page);
  await expect(question(page)).toBeFocused();
  line.deaf = true;
  await page.keyboard.press('Escape');
  await expect(question(page)).toHaveCount(0);
  line.seen = [];
  await line.drop();

  // The navigation that waited is told its end.
  await expect.poll(() => line.seen.some((message) => message.includes('JS.EndLocationChanging'))).toBe(true);
  await at(page, '/recipes/new');
  await expect(nameField(page)).toHaveValue('Набране');
  await back(page);
  await activate(answer(page, 'Покинути'));
  await at(page, '/saved');
});

test('a closing lost with the connection is done again', async ({ page }) => {
  const line = await faulty(page);
  await start(page);
  await typedForm(page);
  await activate(recipesLink(page));
  await expect(question(page)).toBeFocused();
  line.lose = 'close';
  await activate(answer(page, 'Залишитися'));
  await expect.poll(() => line.lose).toBe(null);
  await expect(question(page)).toBeVisible();
  await line.drop();
  await expect(question(page)).toHaveCount(0);
  await at(page, '/recipes/new');
});

test('the question does not cover the error bar', async ({ page }) => {
  await start(page);
  await typedForm(page);
  await activate(recipesLink(page));
  await expect(question(page)).toBeVisible();
  // As the framework shows it after a circuit error.
  await page.evaluate(() => document.getElementById('blazor-error-ui').style.display = 'block');
  await expect(question(page)).toHaveCount(0);
});
