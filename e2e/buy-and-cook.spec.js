const { test, expect } = require('@playwright/test');
const { register, activate } = require('./account');

const card = (page, name) => page.getByTestId('recipe-card').filter({ hasText: name });
const add = (page, name) => card(page, name).getByRole('button', { name: /^Додати: / }).click();
const planBar = (page) => page.getByTestId('plan-bar');
const listPanel = (page) => page.getByRole('dialog', { name: 'Список покупок' });
const products = (page) => page.getByTestId('shopping-list').getByRole('listitem');

test('builds a meal plan and generates a shopping list', async ({ page }) => {
  await register(page);

  await expect(page.getByRole('heading', { name: 'Що готуємо цього тижня?' })).toBeVisible();
  const cards = page.getByTestId('recipe-card');
  await expect(cards.first()).toBeVisible();

  await cards.first().getByRole('button', { name: /^Додати: / }).click();
  await expect(cards.first().getByRole('button', { name: /^У плані: / })).toHaveAttribute('aria-pressed', 'true');
  await expect(planBar(page)).toContainText('1 страва');

  await planBar(page).getByRole('button', { name: 'Відкрити список' }).click();
  await expect(page.getByTestId('plan-dishes').getByRole('listitem').first()).toBeVisible();
  await expect(products(page).first()).toBeVisible();
  await expect(listPanel(page).getByRole('button', { name: 'Зібрати кошик у Сільпо' })).toBeEnabled();

  await expect(page.getByText('Metro')).toHaveCount(0); // hidden behind the flag
});

test('searches by ingredient, and recovers from an empty result', async ({ page }) => {
  await register(page);

  const search = page.getByLabel('Страва або продукт');
  await search.fill('фета');
  await expect(page.getByTestId('recipe-card')).toHaveCount(1);
  await expect(card(page, 'Грецький салат')).toBeVisible();
  await expect(page.getByTestId('hero')).toHaveCount(0);

  await search.fill('ананас');
  await expect(page.getByText('Нічого не знайшли за запитом «ананас»')).toBeVisible();
  await page.getByRole('button', { name: 'Очистити пошук' }).click();
  await expect(search).toHaveValue('');
  await expect(card(page, 'Плов')).toBeVisible();
  await expect(page.getByTestId('hero')).toBeVisible();
});

test('opens a recipe and closes it with Escape', async ({ page }) => {
  await register(page);

  const opener = card(page, 'Плов').getByRole('button', { name: 'Плов', exact: true });
  await activate(opener);
  const panel = page.getByRole('dialog', { name: 'Плов' });
  await expect(panel).toContainText('Інгредієнти');
  await expect(panel.getByRole('link', { name: 'Рецепт на Cookpad' })).toHaveAttribute('rel', 'noopener');

  await page.keyboard.press('Escape');
  await expect(panel).toBeHidden();
  await expect(opener).toBeFocused();
});

test('merges products, removes a dish from the list, and keeps the plan after a reload', async ({ page }) => {
  await register(page);

  await add(page, 'Борщ');
  await add(page, 'Плов');
  await planBar(page).getByRole('button', { name: 'Відкрити список' }).click();
  const onion = products(page).filter({ hasText: 'Цибуля' });
  await expect(onion).toHaveCount(1);
  await expect(onion).toContainText('450 г');

  await listPanel(page).getByRole('button', { name: 'Прибрати: Борщ "Наш"' }).click();
  await expect(page.getByTestId('plan-dishes').getByRole('listitem')).toHaveCount(1);
  await expect(onion).toContainText('200 г');

  await page.reload();
  await page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
  await expect(card(page, 'Плов').getByRole('button', { name: 'У плані: Плов' })).toBeVisible();
  await expect(planBar(page)).toContainText('1 страва');
});
