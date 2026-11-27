import { Page, expect } from '@playwright/test';

export const PASSWORD = 'a-long-enough-password';

let counter = 0;

/** An email no earlier run has used: the suite shares one database, so users must never collide. */
export function uniqueEmail(label = 'user'): string {
  return `e2e-${label}-${Date.now()}-${++counter}@example.com`;
}

/** Registers through the UI and lands, signed in, on the wallet. */
export async function register(page: Page, email: string, password = PASSWORD): Promise<void> {
  await page.goto('/register');
  await page.getByLabel('Email').fill(email);
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByLabel('Confirm password').fill(password);
  await page.getByRole('button', { name: 'Create account' }).click();
  await expect(page).toHaveURL(/\/wallet$/);
  await expect(page.getByRole('heading', { name: 'Wallet' })).toBeVisible();
}

export async function signIn(page: Page, email: string, password = PASSWORD): Promise<void> {
  await page.getByLabel('Email').fill(email);
  await page.getByLabel('Password').fill(password);
  await page.getByRole('button', { name: 'Sign in' }).click();
}

export async function openUsdAccount(page: Page): Promise<void> {
  await page.getByRole('button', { name: 'Open a USD account' }).click();
  await expect(page.getByText('Your USD account is ready.')).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Your accounts' })).toBeVisible();
}

// Locators are scoped to the page's named region. During a route change the previous page is still on screen for a
// moment, and both pages have an "Amount" field - an unscoped getByLabel('Amount') can land on the page being left.
const fundForm = (page: Page) => page.getByRole('region', { name: 'Add test funds' });
const paymentForm = (page: Page) => page.getByRole('region', { name: 'Make a payment' });

export async function addFunds(page: Page, amount?: string): Promise<void> {
  if (amount !== undefined) {
    await fundForm(page).getByLabel('Amount').fill(amount);
  }
  await fundForm(page).getByRole('button', { name: 'Add funds' }).click();
}

/** Navigates to the payments page and waits until the payment form is really there. */
export async function goToPayments(page: Page): Promise<void> {
  await page.getByRole('link', { name: 'Payments' }).click();
  await expect(paymentForm(page)).toBeVisible();
}

/** Navigates to the wallet page and waits until it has rendered its accounts. */
export async function goToWallet(page: Page): Promise<void> {
  await page.getByRole('link', { name: 'Wallet' }).click();
  await expect(page.getByRole('heading', { name: 'Your accounts' })).toBeVisible();
}

export async function pay(page: Page, amount: string, reference: string): Promise<void> {
  const form = paymentForm(page);
  await form.getByLabel('Amount').fill(amount);
  await form.getByLabel('What is this payment for?').fill(reference);
  await form.getByRole('button', { name: 'Pay', exact: true }).click();
}

/** The payment form's submit button (its name changes to "Paying…" while a payment is in flight). */
export function payButton(page: Page) {
  return paymentForm(page).getByRole('button', { name: /^Pay/ });
}

/** The balance shown on the wallet page, as text ("$70.00"). */
export function balance(page: Page) {
  return page.locator('.balance');
}
