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

const isWebKit = (page) => page.context().browser().browserType().name() === 'webkit';

// Safari does not focus a button on click. Where a test then looks at the focus, WebKit presses it by keyboard.
const activate = (button) => isWebKit(button.page()) ? button.press('Enter') : button.click();

// Safari's Tab passes links and buttons by; Option+Tab visits them.
const tabKey = (page) => isWebKit(page) ? 'Alt+Tab' : 'Tab';

// After a press of the delete question, or of the button that asks it, Home.razor.js drops a click near the same
// point for 500 ms. Where the layout puts the next button there is the machine's own affair, so a test waits.
const pastRepeat = (page) => page.waitForTimeout(600);

module.exports = { register, signUp, activate, tabKey, pastRepeat };
