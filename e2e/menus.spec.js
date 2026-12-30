const { test, expect } = require('@playwright/test');
const { register, tabKey } = require('./account');
const { recipes } = require('../src/BuyAndCook.Mobile/wwwroot/data/recipes.json');

const borscht = recipes.find((recipe) => recipe.id === 'borscht-ua');
const ready = (page) => page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
const heading = (page, name) => page.getByRole('heading', { level: 1, name });
const cards = (page) => page.locator('.ui-menu-card');
const search = (page) => page.getByLabel('Назва, тема, автор або страва');

// DESIGN.md: no sideways scrolling, targets from 44px, at most one lime button.
async function expectUiRules(page) {
  const { width, height } = page.viewportSize();
  for (const tried of [320, width]) {
    await page.setViewportSize({ width: tried, height });
    expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0);
    const small = await page.locator('.ui').locator('a, button, input').filter({ visible: true }).evaluateAll((elements) => elements
      .filter((el) => el.getBoundingClientRect().height < 43.9 || el.getBoundingClientRect().width < 43.9)
      .map((el) => el.outerHTML));
    expect(small).toEqual([]);
  }
  await expect(page.getByRole('heading', { level: 1 })).toHaveCount(1);
  expect(await page.locator('.ui-btn-lime').filter({ visible: true }).count()).toBeLessThanOrEqual(1);
}

async function fromHomeToMenu(page) {
  await page.getByRole('link', { name: 'Готові меню' }).click();
  await expect(heading(page, 'Готові меню')).toBeVisible();
  await expect(page).toHaveTitle('Готові меню · BuyAndCook');
  await expect(cards(page)).toHaveCount(2);
  await expectUiRules(page);

  await search(page).fill('ананас');
  await search(page).press('Enter');
  await expect(page).toHaveURL((url) => url.searchParams.get('q') === 'ананас');
  await expect(page.getByText('Нічого не знайшли за запитом «ананас»')).toBeVisible();
  await expectUiRules(page);
  await page.getByRole('link', { name: 'Очистити пошук' }).click();
  await expect(cards(page)).toHaveCount(2);

  await search(page).fill('БОРЩ');
  await page.getByRole('button', { name: 'Шукати' }).click();
  await expect(page.getByText('Знайдено 1 меню')).toBeVisible();
  await expect(cards(page)).toHaveCount(1);
  // The whole card opens the menu.
  await cards(page).click({ position: { x: 20, y: 20 } });
  await expect(page).toHaveURL(/\/menus\/home-week$/);
  await expect(heading(page, 'Домашній тиждень')).toBeVisible();
  await expect(page).toHaveTitle('Домашній тиждень · BuyAndCook');
  await expect(page.getByRole('heading', { level: 2 })).toHaveCount(7);
  await expect(page.getByText('На цей день страв немає.')).toHaveCount(1);
  await expectUiRules(page);
}

// A dish far down the page: Back must return to the same place.
async function recipeAndBack(page) {
  await page.setViewportSize({ width: page.viewportSize().width, height: 500 });
  const dish = page.locator('.ui-week a').last();
  await dish.scrollIntoViewIfNeeded();
  const scrolled = await page.evaluate(() => window.scrollY);
  expect(scrolled).toBeGreaterThan(0);
  const name = (await dish.textContent()).trim();
  await dish.click();
  await ready(page);
  await expect(page.getByRole('dialog', { name })).toBeVisible();
  await page.goBack();
  await expect(page).toHaveURL(/\/menus\/home-week$/);
  await expect(heading(page, 'Домашній тиждень')).toBeAttached();
  await expect.poll(() => page.evaluate(() => window.scrollY)).toBe(scrolled);
}

for (const width of [360, 1440]) {
  test(`a guest finds a menu, opens a recipe and comes back at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 800 });
    await page.goto('/');
    await ready(page);
    await fromHomeToMenu(page);
    await recipeAndBack(page);

    await page.getByRole('link', { name: 'Увійти', exact: true }).click();
    await expect(page).toHaveURL(/\/login\?returnUrl=%2Fmenus%2Fhome-week$/);
    await page.getByRole('link', { name: 'Переглянути рецепти без входу' }).click();
    await expect(page).toHaveURL(/\/menus\/home-week$/);
    await page.getByRole('link', { name: 'Увійти', exact: true }).click();
    await signUpOnStaticPage(page);
    await expect(page).toHaveURL(/\/menus\/home-week$/);
    await expect(page.getByRole('button', { name: 'Вийти' })).toBeVisible();
  });

  test(`a signed-in user reaches the menus from an empty week at ${width}px`, async ({ page }) => {
    await page.setViewportSize({ width, height: 800 });
    await register(page);
    await page.goto('/calendar');
    await ready(page);
    await fromHomeToMenu(page);
    await expect(page.getByRole('button', { name: 'Вийти' })).toBeVisible();
    await page.getByRole('link', { name: borscht.name }).click();
    await ready(page);
    await expect(page.getByRole('dialog', { name: borscht.name }).getByRole('listitem').filter({ hasText: borscht.steps[0] })).toBeVisible();
  });
}

test('the keyboard searches and opens a menu and a recipe', async ({ page }) => {
  await page.goto('/menus');
  // The header's links and the button come first.
  for (let i = 0; i < 12 && !(await search(page).evaluate((el) => el === document.activeElement)); i++) await page.keyboard.press(tabKey(page));
  await page.keyboard.type('вихідні');
  await page.keyboard.press(tabKey(page));
  await expect(page.getByRole('button', { name: 'Шукати' })).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(cards(page)).toHaveCount(1);
  await page.getByRole('link', { name: 'Смачні вихідні' }).focus();
  await page.keyboard.press('Enter');
  await expect(heading(page, 'Смачні вихідні')).toBeVisible();
  await page.locator('.ui-week a').first().focus();
  await page.keyboard.press('Enter');
  await ready(page);
  await expect(page.getByRole('dialog')).toBeVisible();
});

test('a long unbroken title, author or topic never scrolls sideways at 320px', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 800 });
  await page.goto('/menus/home-week');
  for (const text of [heading(page, 'Домашній тиждень'), page.locator('.ui-menu-about p').first(), page.locator('.ui-menu-about p').last()]) {
    await text.evaluate((el) => (el.textContent = 'Щ'.repeat(100)));
  }
  expect(await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth)).toBeLessThanOrEqual(0);
});

test('an unknown menu is a 404 page', async ({ page }) => {
  const response = await page.goto('/menus/no-such-menu');
  expect(response.status()).toBe(404);
  await expect(heading(page, 'Такої сторінки немає')).toBeVisible();
});

test('a guest reaches the menus from the help', async ({ page }) => {
  await page.goto('/help');
  await page.getByRole('link', { name: 'Відкрити готові меню' }).click();
  await expect(cards(page)).toHaveCount(2);
});

// The page after sign-up is static: it has no mark of a live circuit to wait for.
async function signUpOnStaticPage(page) {
  const form = page.locator('form[action="/account/register"]');
  await form.getByLabel('Email').fill(`e2e-${Date.now()}-${Math.random().toString(36).slice(2)}@example.com`);
  await form.getByLabel('Пароль').fill('Test-password-1');
  await form.getByRole('button', { name: 'Зареєструватися' }).click();
}
