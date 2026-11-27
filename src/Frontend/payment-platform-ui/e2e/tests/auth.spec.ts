import { expect, test } from '@playwright/test';

import { PASSWORD, addFunds, balance, openUsdAccount, register, signIn, uniqueEmail } from '../support';

test('a signed-out visitor is sent to sign in, and returned to the page they wanted afterwards', async ({ page }) => {
  const email = uniqueEmail('return');
  await register(page, email);
  await page.getByRole('button', { name: 'Sign out' }).click();
  await expect(page).toHaveURL(/\/login/);

  await page.goto('/payments');
  await expect(page).toHaveURL(/\/login\?returnUrl=%2Fpayments/);
  await signIn(page, email);

  await expect(page).toHaveURL(/\/payments$/);
  await expect(page.getByRole('heading', { name: 'Payments' })).toBeVisible();
});

test('a reload keeps the user signed in (the session is restored from the refresh token)', async ({ page }) => {
  const email = uniqueEmail('reload');
  await register(page, email);
  await openUsdAccount(page);
  await addFunds(page, '40');
  await expect(balance(page)).toContainText('$40.00');

  await page.reload();

  await expect(page).toHaveURL(/\/wallet$/);
  await expect(page.getByText(email)).toBeVisible();
  await expect(balance(page)).toContainText('$40.00');
});

test('signing out clears the session, and signing back in finds the same account', async ({ page }) => {
  const email = uniqueEmail('signout');
  await register(page, email);
  await openUsdAccount(page);
  await addFunds(page, '55');

  await page.getByRole('button', { name: 'Sign out' }).click();
  await expect(page).toHaveURL(/\/login/);
  await expect(page.getByRole('link', { name: 'Sign in' }).first()).toBeVisible();

  // A reload after signing out must not resurrect the session.
  await page.reload();
  await expect(page).toHaveURL(/\/login/);

  await signIn(page, email);
  await expect(page).toHaveURL(/\/wallet$/);
  await expect(balance(page)).toContainText('$55.00');
});

test('wrong credentials are rejected with a message and the user stays on the sign-in page', async ({ page }) => {
  const email = uniqueEmail('wrongpw');
  await register(page, email);
  await page.getByRole('button', { name: 'Sign out' }).click();

  await signIn(page, email, 'definitely-the-wrong-password');

  await expect(page.getByRole('alert').filter({ hasText: /invalid email or password/i })).toBeVisible();
  await expect(page).toHaveURL(/\/login/);
});

test('registering an email that is already taken says so', async ({ page }) => {
  const email = uniqueEmail('dupe');
  await register(page, email);
  await page.getByRole('button', { name: 'Sign out' }).click();

  await page.goto('/register');
  await page.getByLabel('Email').fill(email);
  await page.getByLabel('Password', { exact: true }).fill(PASSWORD);
  await page.getByLabel('Confirm password').fill(PASSWORD);
  await page.getByRole('button', { name: 'Create account' }).click();

  await expect(page.getByRole('alert').filter({ hasText: /./ })).toBeVisible();
  await expect(page).toHaveURL(/\/register/);
});

test("one user never sees another user's accounts", async ({ browser }) => {
  const alice = await browser.newContext();
  const bob = await browser.newContext();
  const alicePage = await alice.newPage();
  const bobPage = await bob.newPage();

  await register(alicePage, uniqueEmail('alice'));
  await openUsdAccount(alicePage);
  await addFunds(alicePage, '500');
  await expect(balance(alicePage)).toContainText('$500.00');

  await register(bobPage, uniqueEmail('bob'));
  await expect(bobPage.getByRole('heading', { name: 'Open your account' })).toBeVisible();
  await expect(bobPage.getByText('$500.00')).toHaveCount(0);

  await alice.close();
  await bob.close();
});

test('an off-site returnUrl is ignored: signing in lands on the wallet, not on the attacker', async ({ page }) => {
  const email = uniqueEmail('redirect');
  await register(page, email);
  await page.getByRole('button', { name: 'Sign out' }).click();

  await page.goto('/login?returnUrl=https%3A%2F%2Fevil.example%2Fphish');
  await signIn(page, email);

  await expect(page).toHaveURL(/localhost:4200\/wallet$/);
});
