// A new account per test run: the app requires sign-in and keeps the plan per user.
async function register(page) {
  await page.goto('/login');
  await signUp(page);
}

// Fills the registration form of the login page that is already open.
async function signUp(page) {
  const form = page.locator('form[action="/account/register"]');
  await form.getByLabel('Email').fill(`e2e-${Date.now()}-${Math.random().toString(36).slice(2)}@example.com`);
  await form.getByLabel('Пароль').fill('Test-password-1');
  await form.getByRole('button', { name: 'Зареєструватися' }).click();
  await page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
}

module.exports = { register, signUp };
