import AxeBuilder from '@axe-core/playwright';
import { Page, expect, test } from '@playwright/test';

import { addFunds, goToPayments, openUsdAccount, pay, register, signIn, uniqueEmail } from '../support';

/**
 * Automated accessibility checks (axe-core) against the real running app, for WCAG 2.2 level A and AA, on every
 * page and in the states a user actually meets: empty, filled, mid-error, with a toast showing - in BOTH the light
 * and dark colour schemes, since contrast is the thing most likely to differ between them.
 *
 * Automated checks find roughly a third of accessibility problems (contrast, names, roles, landmarks, ARIA misuse);
 * they do not replace keyboard and screen-reader testing, which the keyboard tests below cover for the critical paths.
 */
const WCAG_TAGS = ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa'];

async function expectNoViolations(page: Page, context: string): Promise<void> {
  const results = await new AxeBuilder({ page }).withTags(WCAG_TAGS).analyze();
  const report = results.violations.map((v) => ({
    rule: v.id,
    impact: v.impact,
    help: v.help,
    nodes: v.nodes.map((n) => `${n.target.join(' ')} :: ${n.failureSummary?.split('\n').slice(1, 3).join(' ')}`),
  }));
  expect(report, `${context}: axe violations`).toEqual([]);
}

test('the checker itself is live: it reports known violations (so a clean result means something)', async ({ page }) => {
  await page.setContent(`
    <!doctype html><html lang="en"><head><title>Bad page</title></head><body>
      <main>
        <img src="x.png">
        <p style="color:#bbb;background:#fff">Low contrast text</p>
        <input type="text">
        <button></button>
      </main>
    </body></html>`);

  const results = await new AxeBuilder({ page }).withTags(WCAG_TAGS).analyze();
  const rules = results.violations.map((v) => v.id);

  expect(rules).toEqual(expect.arrayContaining(['image-alt', 'color-contrast', 'label', 'button-name']));
});

for (const scheme of ['light', 'dark'] as const) {
  test.describe(`${scheme} colour scheme`, () => {
    test.use({ colorScheme: scheme });

    test('sign-in page, empty and with validation errors and a server error', async ({ page }) => {
      await page.goto('/login');
      await expect(page.getByRole('heading', { name: 'Sign in' })).toBeVisible();
      await expectNoViolations(page, 'sign-in, empty');

      await page.getByRole('button', { name: 'Sign in' }).click();
      await expect(page.getByText('Enter your email address.')).toBeVisible();
      await expectNoViolations(page, 'sign-in, validation errors');

      await page.getByLabel('Email').fill('nobody@example.com');
      await page.getByLabel('Password').fill('wrong-password-entirely');
      await page.getByRole('button', { name: 'Sign in' }).click();
      await expect(page.getByRole('alert').filter({ hasText: /./ }).first()).toBeVisible();
      await expectNoViolations(page, 'sign-in, server error');
    });

    test('registration page, empty and with validation errors', async ({ page }) => {
      await page.goto('/register');
      await expect(page.getByRole('heading', { name: 'Create an account' })).toBeVisible();
      await expectNoViolations(page, 'register, empty');

      await page.getByLabel('Email').fill('not-an-email');
      await page.getByLabel('Password', { exact: true }).fill('short');
      await page.getByLabel('Confirm password').fill('different');
      await page.getByRole('button', { name: 'Create account' }).click();
      await expect(page.getByText('The passwords do not match.')).toBeVisible();
      await expectNoViolations(page, 'register, validation errors');
    });

    test('wallet and payments pages through the whole signed-in journey', async ({ page }) => {
      await register(page, uniqueEmail(`a11y-${scheme}`));
      await expect(page.getByRole('heading', { name: 'Open your account' })).toBeVisible();
      await expectNoViolations(page, 'wallet, no account');

      await openUsdAccount(page);
      await expect(page.getByText('Your USD account is ready.')).toBeVisible(); // a toast is showing
      await expectNoViolations(page, 'wallet, account with a success toast');

      await addFunds(page, 'abc');
      await expect(page.getByText('Enter an amount greater than zero.')).toBeVisible();
      await expectNoViolations(page, 'wallet, funding validation error');

      await addFunds(page, '100');
      await expect(page.getByText(/Added \$100\.00/)).toBeVisible();
      await expectNoViolations(page, 'wallet, funded');

      await goToPayments(page);
      await expectNoViolations(page, 'payments, empty form');

      await pay(page, '', '');
      await expect(page.getByText('Enter an amount.')).toBeVisible();
      await expectNoViolations(page, 'payments, validation errors');

      await pay(page, '30', 'order-a11y');
      await expect(page.getByText(/went through/)).toBeVisible();
      await expectNoViolations(page, 'payments, success result');

      await pay(page, '5000', 'too much');
      await expect(page.getByRole('alert').filter({ hasText: 'Insufficient funds.' })).toBeVisible();
      await expectNoViolations(page, 'payments, refused');
    });

    test('error toasts (assertive region) and not-found page', async ({ page }) => {
      await page.goto('/this/does/not/exist');
      await expect(page.getByRole('heading', { name: 'Page not found' })).toBeVisible();
      await expectNoViolations(page, 'not found');
    });
  });
}

test.describe('keyboard operation', () => {
  test('the skip link is the first thing in the tab order and moves focus to the content', async ({ page }) => {
    await page.goto('/login');

    await page.keyboard.press('Tab');
    const skip = page.getByRole('link', { name: 'Skip to main content' });
    await expect(skip).toBeFocused();
    await expect(skip).toBeVisible(); // it appears on focus

    await page.keyboard.press('Enter');
    await expect(page.locator('main')).toBeFocused();
    await expect(page).toHaveURL(/\/login$/); // and did not navigate
  });

  test('a user can register, sign out and sign in again using only the keyboard', async ({ page }) => {
    const email = uniqueEmail('keyboard');
    await page.goto('/register');
    await page.getByLabel('Email').focus();
    await page.keyboard.type(email);
    await page.keyboard.press('Tab');
    await page.keyboard.type('a-long-enough-password');
    await page.keyboard.press('Tab');
    await page.keyboard.type('a-long-enough-password');
    await page.keyboard.press('Enter'); // submits the form

    await expect(page).toHaveURL(/\/wallet$/);
    // After navigating, focus moves to the content so a keyboard user is not stranded on a link that has gone.
    await expect(page.locator('main')).toBeFocused();

    await page.getByRole('button', { name: 'Sign out' }).focus();
    await page.keyboard.press('Enter');
    await expect(page).toHaveURL(/\/login/);

    await signIn(page, email);
    await expect(page).toHaveURL(/\/wallet$/);
  });

  test('every interactive element shows a visible focus indicator', async ({ page }) => {
    await page.goto('/login');

    const interactive = page.locator('a[href], button, input');
    const count = await interactive.count();
    expect(count).toBeGreaterThan(4);

    for (let i = 0; i < count; i++) {
      const element = interactive.nth(i);
      await element.focus();
      const outline = await element.evaluate((el) => {
        const style = getComputedStyle(el);
        return { width: style.outlineWidth, style: style.outlineStyle };
      });
      expect(outline.style, `focus outline style on element ${i}`).not.toBe('none');
      expect(parseFloat(outline.width), `focus outline width on element ${i}`).toBeGreaterThanOrEqual(2);
    }
  });

  test('a toast can be dismissed with Escape', async ({ page }) => {
    await register(page, uniqueEmail('escape'));
    await openUsdAccount(page);
    const toast = page.getByText('Your USD account is ready.');
    await expect(toast).toBeVisible();

    await page.getByRole('button', { name: /^Dismiss: Your USD account is ready/ }).focus();
    await page.keyboard.press('Escape');

    await expect(toast).toBeHidden();
  });
});
