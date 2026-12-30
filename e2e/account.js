// A new account per test run: the app requires sign-in and keeps the plan per user.
async function register(page) {
  await page.goto('/login');
  return signUp(page);
}

// Fills the registration form of the login page that is already open.
async function signUp(page) {
  const form = page.locator('form[action="/account/register"]');
  const credentials = { email: `e2e-${Date.now()}-${Math.random().toString(36).slice(2)}@example.com`, password: 'Test-password-1' };
  await form.getByLabel('Email').fill(credentials.email);
  await form.getByLabel('Пароль').fill(credentials.password);
  await form.getByRole('button', { name: 'Зареєструватися' }).click();
  await page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
  return credentials;
}

module.exports = { register, signUp };
