// A new account per test run: the app requires sign-in and keeps the plan per user.
async function register(page) {
  await page.goto('/login');
  return signUp(page);
}

// Fills the registration form of the login page that is already open.
async function signUp(page) {
  const form = page.locator('form[action="/account/register"]');
  const account = { email: `e2e-${Date.now()}-${Math.random().toString(36).slice(2)}@example.com`, password: 'Test-password-1' };
  await form.getByLabel('Email').fill(account.email);
  await form.getByLabel('Пароль').fill(account.password);
  await form.getByRole('button', { name: 'Зареєструватися' }).click();
  await page.waitForSelector('[data-testid="interactive-ready"]', { state: 'attached' });
  return account;
}

// Safari does not focus a button on click. Where a test then looks at the focus, WebKit presses it by keyboard.
const activate = (button) => button.page().context().browser().browserType().name() === 'webkit'
  ? button.press('Enter')
  : button.click();

module.exports = { register, signUp, activate };
