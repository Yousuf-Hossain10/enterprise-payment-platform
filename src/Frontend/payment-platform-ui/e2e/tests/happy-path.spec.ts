import { expect, test } from '@playwright/test';

import { addFunds, balance, goToPayments, goToWallet, openUsdAccount, pay, payButton, register, uniqueEmail } from '../support';

/**
 * The one true smoke test for the platform (Phase 10's Definition of Done): a brand-new person registers, opens an
 * account, adds funds, makes a payment, and sees their balance change - through the real browser, gateway,
 * Identity, Wallet and Payment services, Postgres and RabbitMQ.
 */
test('register, open an account, add funds, pay, and see the updated balance', async ({ page }) => {
  const email = uniqueEmail('happy');

  await test.step('register: a new user lands signed in on an empty wallet', async () => {
    await register(page, email);
    await expect(page.getByText(email)).toBeVisible();
    await expect(page.getByRole('button', { name: 'Sign out' })).toBeVisible();
    await expect(page.getByRole('heading', { name: 'Open your account' })).toBeVisible();
  });

  await test.step('open an account', async () => {
    await openUsdAccount(page);
    await expect(balance(page)).toContainText('$0.00');
  });

  await test.step('add test funds', async () => {
    await addFunds(page); // the default amount is 100
    await expect(page.getByText('Added $100.00. New balance $100.00.')).toBeVisible();
    await expect(balance(page)).toContainText('$100.00');
  });

  await test.step('pay $30', async () => {
    await goToPayments(page);
    await expect(page.getByText('Paying from your USD account')).toContainText('$100.00');

    await pay(page, '30', 'e2e order');

    await expect(page.getByText(/Payment of \$30\.00 to .e2e order. went through\./)).toBeVisible();
    await expect(page.getByText(/Your balance is now \$70\.00/)).toBeVisible();
  });

  await test.step('the wallet shows the updated balance', async () => {
    await goToWallet(page);
    await expect(balance(page)).toContainText('$70.00');
  });
});

test('a payment larger than the balance is refused clearly and no money moves', async ({ page }) => {
  await register(page, uniqueEmail('overspend'));
  await openUsdAccount(page);
  await addFunds(page, '20');
  await expect(balance(page)).toContainText('$20.00');

  await goToPayments(page);
  await pay(page, '50', 'too much');

  await expect(page.getByRole('alert').filter({ hasText: 'Insufficient funds.' })).toBeVisible();
  await expect(page.getByText(/went through/)).toHaveCount(0);

  await goToWallet(page);
  await expect(balance(page)).toContainText('$20.00');
});

test('paying twice for the same thing takes the money twice (each submit is a new payment)', async ({ page }) => {
  await register(page, uniqueEmail('twice'));
  await openUsdAccount(page);
  await addFunds(page, '100');

  await goToPayments(page);
  await pay(page, '10', 'coffee');
  await expect(page.getByText(/Your balance is now \$90\.00/)).toBeVisible();
  await pay(page, '10', 'coffee');
  await expect(page.getByText(/Your balance is now \$80\.00/)).toBeVisible();
});

test('the same click cannot spend money twice: the pay button is disabled while the payment is in flight', async ({ page }) => {
  await register(page, uniqueEmail('inflight'));
  await openUsdAccount(page);
  await addFunds(page, '100');
  await goToPayments(page);

  // Slow the capture response so the in-flight state is observable.
  await page.route('**/api/v1/payments/*/capture', async (route) => {
    await new Promise((resolve) => setTimeout(resolve, 600));
    await route.continue();
  });

  await pay(page, '25', 'slow one');
  await expect(payButton(page)).toBeDisabled();
  await expect(page.getByText(/Your balance is now \$75\.00/)).toBeVisible();
});
