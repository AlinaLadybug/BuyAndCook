const { test, expect } = require('@playwright/test');
const { register } = require('./account');

// The forms themselves need a Google or Facebook sign-in, which has no stub here: see SocialSignInTests.
test('the password pages turn away those they are not for', async ({ page }) => {
  await page.goto('/link-account');
  await expect(page).toHaveURL(/\/login\?error=external$/);

  await page.goto('/set-password');
  await expect(page).toHaveURL(/\/login\?ReturnUrl=%2Fset-password$/);

  await register(page);
  await page.goto('/set-password');
  await expect(page.getByText('У цьому акаунті вже є пароль.')).toBeVisible();
  await expect(page.locator('form[action="/account/set-password"]')).toHaveCount(0);
});
