import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';

import { provideAuthStub } from '../../testing/auth-testing';
import { PaymentsPage } from './payments-page';

const account = (balance: number, id = 'a1', currency = 'USD') => ({ id, currency, balance, createdAtUtc: '2026-01-01T00:00:00Z' });
const payment = (status: string, amount = 30, extra: object = {}) => ({
  id: 'p1', accountId: 'a1', amount, reference: 'order-1', status, createdAtUtc: '2026-01-01T00:00:00Z', failureReason: null, ...extra,
});

describe('PaymentsPage', () => {
  let http: HttpTestingController;

  async function render(accounts: unknown[] = [account(100)]) {
    TestBed.configureTestingModule({
      imports: [PaymentsPage],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([]), provideAuthStub(true).provider],
    });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(PaymentsPage);
    fixture.detectChanges();
    http.expectOne('/api/v1/accounts').flush(accounts);
    await settle(fixture);
    return fixture;
  }

  async function settle(fixture: ComponentFixture<PaymentsPage>) {
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
  }

  const el = (fixture: ComponentFixture<PaymentsPage>) => fixture.nativeElement as HTMLElement;
  const text = (fixture: ComponentFixture<PaymentsPage>) => el(fixture).textContent?.replace(/\s+/g, ' ') ?? '';
  const keyOf = (request: TestRequest) => request.request.headers.get('Idempotency-Key');

  function type(fixture: ComponentFixture<PaymentsPage>, id: string, value: string) {
    const input = el(fixture).querySelector<HTMLInputElement>(`#${id}`)!;
    input.value = value;
    input.dispatchEvent(new Event('input'));
  }

  async function submit(fixture: ComponentFixture<PaymentsPage>, amount?: string, reference?: string) {
    if (amount !== undefined) type(fixture, 'pay-amount', amount);
    if (reference !== undefined) type(fixture, 'pay-reference', reference);
    el(fixture).querySelector('form')!.dispatchEvent(new Event('submit'));
    await settle(fixture);
  }

  /** Drives a payment that goes through: create -> capture -> background refresh. */
  async function completeSuccessfully(fixture: ComponentFixture<PaymentsPage>, newBalance = 70) {
    const create = http.expectOne('/api/v1/payments');
    create.flush(payment('Created'));
    await settle(fixture);
    http.expectOne('/api/v1/payments/p1/capture').flush(payment('Captured'));
    await settle(fixture);
    http.expectOne('/api/v1/accounts').flush([account(newBalance)]);
    await settle(fixture);
  }

  afterEach(() => http.verify());

  it('tells a user with no account to open one first, with a link', async () => {
    const fixture = await render([]);

    expect(el(fixture).querySelector('h2')?.textContent).toContain('You need an account first');
    expect(el(fixture).querySelector('a[href="/wallet"]')).not.toBeNull();
    expect(el(fixture).querySelector('form')).toBeNull();
  });

  it('shows which account is paying and its balance when there is just one', async () => {
    const fixture = await render([account(100)]);

    expect(text(fixture)).toContain('Paying from your USD account');
    expect(text(fixture)).toContain('$100.00');
    expect(el(fixture).querySelector('select')).toBeNull();
  });

  describe('paying', () => {
    it('creates then captures the payment, with a key for each, and confirms with the updated balance', async () => {
      const fixture = await render();

      await submit(fixture, '30', 'order-1');
      const create = http.expectOne('/api/v1/payments');
      expect(create.request.body).toEqual({ accountId: 'a1', amount: 30, reference: 'order-1' });
      expect(keyOf(create)).toMatch(/^pay-/);
      create.flush(payment('Created'));
      await settle(fixture);

      const capture = http.expectOne('/api/v1/payments/p1/capture');
      // The capture key is derived from the payment id, so repeating a capture can never debit twice.
      expect(keyOf(capture)).toBe('capture-p1');
      capture.flush(payment('Captured'));
      await settle(fixture);
      http.expectOne('/api/v1/accounts').flush([account(70)]);
      await settle(fixture);

      const result = el(fixture).querySelector('[role="status"].result')!;
      expect(result.textContent?.replace(/\s+/g, ' ')).toContain('Payment of $30.00 to “order-1” went through.');
      expect(result.textContent).toContain('Your balance is now $70.00');
    });

    it('clears the amount and reference after success, ready for the next payment', async () => {
      const fixture = await render();

      await submit(fixture, '30', 'order-1');
      await completeSuccessfully(fixture);

      expect(el(fixture).querySelector<HTMLInputElement>('#pay-amount')!.value).toBe('');
      expect(el(fixture).querySelector<HTMLInputElement>('#pay-reference')!.value).toBe('');
    });

    it.each([
      ['', 'order-1', 'Enter an amount.', 'pay-amount-error'],
      ['0', 'order-1', 'greater than zero', 'pay-amount-error'],
      ['10.005', 'order-1', 'two decimal places', 'pay-amount-error'],
      ['30', '', 'Enter a short reference', 'pay-reference-error'],
    ])('rejects amount "%s" / reference "%s" before sending anything', async (amount, reference, message, errorId) => {
      const fixture = await render();

      await submit(fixture, amount, reference);

      expect(el(fixture).querySelector(`#${errorId}`)?.textContent).toContain(message);
      http.expectNone('/api/v1/payments');
    });

    it('ties each field error to its input for assistive technology', async () => {
      const fixture = await render();

      await submit(fixture, '', '');

      const amount = el(fixture).querySelector('#pay-amount')!;
      expect(amount.getAttribute('aria-invalid')).toBe('true');
      expect(amount.getAttribute('aria-describedby')).toBe('pay-amount-error');
      expect(el(fixture).querySelector('#pay-reference')!.getAttribute('aria-describedby')).toBe('pay-reference-error');
    });

    it('disables the button while paying so a double click cannot pay twice', async () => {
      const fixture = await render();

      await submit(fixture, '30', 'order-1');

      const button = el(fixture).querySelector<HTMLButtonElement>('form button[type="submit"]')!;
      expect(button.disabled).toBe(true);
      expect(button.textContent).toContain('Paying');
      http.expectOne('/api/v1/payments').flush(payment('Created'));
      await settle(fixture);
      http.expectOne('/api/v1/payments/p1/capture').flush(payment('Captured'));
      await settle(fixture);
      http.expectOne('/api/v1/accounts').flush([account(70)]);
    });
  });

  describe('when the wallet says no', () => {
    async function overspend(fixture: ComponentFixture<PaymentsPage>) {
      await submit(fixture, '500', 'too-much');
      http.expectOne('/api/v1/payments').flush(payment('Created', 500));
      await settle(fixture);
      http.expectOne('/api/v1/payments/p1/capture').flush(
        { title: 'Payment could not be captured', detail: 'Insufficient funds.' },
        { status: 422, statusText: 'Unprocessable Entity' },
      );
      await settle(fixture);
    }

    it('shows the reason in an alert and no success message', async () => {
      const fixture = await render();

      await overspend(fixture);
      http.expectOne('/api/v1/accounts').flush([account(100)]);
      await settle(fixture);

      expect(el(fixture).querySelector('[role="alert"].form-error')?.textContent).toContain('Insufficient funds.');
      expect(el(fixture).querySelector('[role="status"].result')?.textContent?.trim()).toBe('');
    });

    it('re-enables the form and re-reads the balances, since the payment is now recorded as failed', async () => {
      const fixture = await render();

      await overspend(fixture);

      expect(el(fixture).querySelector<HTMLButtonElement>('form button[type="submit"]')!.disabled).toBe(false);
      http.expectOne('/api/v1/accounts').flush([account(100)]);
    });

    it('treats the next try as a NEW payment with a new key', async () => {
      const fixture = await render();

      await submit(fixture, '500', 'too-much');
      const first = http.expectOne('/api/v1/payments');
      const firstKey = keyOf(first);
      first.flush(payment('Created', 500));
      await settle(fixture);
      http.expectOne('/api/v1/payments/p1/capture').flush({ detail: 'Insufficient funds.' }, { status: 422, statusText: 'Unprocessable Entity' });
      await settle(fixture);
      http.expectOne('/api/v1/accounts').flush([account(100)]);
      await settle(fixture);

      await submit(fixture);
      const second = http.expectOne('/api/v1/payments');

      expect(keyOf(second)).not.toBe(firstKey);
      second.flush(payment('Created', 500), { status: 201, statusText: 'Created' });
      await settle(fixture);
      // The second attempt proceeds on to its own capture; settle it so no request is left dangling.
      http.expectOne('/api/v1/payments/p1/capture').flush(payment('Captured', 500));
      await settle(fixture);
      http.expectOne('/api/v1/accounts').flush([account(100)]);
    });
  });

  describe('when the outcome is unknown', () => {
    it('keeps the same payment key on retry after a network failure, so the server can recognise a replay', async () => {
      const fixture = await render();

      await submit(fixture, '30', 'order-1');
      const first = http.expectOne('/api/v1/payments');
      const firstKey = keyOf(first);
      first.error(new ProgressEvent('error'));
      await settle(fixture);

      expect(el(fixture).querySelector('[role="alert"].form-error')?.textContent).toMatch(/cannot reach the server/i);

      await submit(fixture);
      const retry = http.expectOne('/api/v1/payments');
      expect(keyOf(retry)).toBe(firstKey);
      retry.flush(payment('Created'));
      await settle(fixture);
      http.expectOne('/api/v1/payments/p1/capture').flush(payment('Captured'));
      await settle(fixture);
      http.expectOne('/api/v1/accounts').flush([account(70)]);
    });

    it('also keeps the key when the gateway answers 502 during capture, and the retry re-captures the same payment', async () => {
      const fixture = await render();

      await submit(fixture, '30', 'order-1');
      const create = http.expectOne('/api/v1/payments');
      const payKey = keyOf(create);
      create.flush(payment('Created'));
      await settle(fixture);
      http.expectOne('/api/v1/payments/p1/capture').flush('', { status: 502, statusText: 'Bad Gateway' });
      await settle(fixture);

      expect(el(fixture).querySelector('[role="alert"].form-error')?.textContent).toMatch(/temporarily unavailable/i);

      await submit(fixture);
      // Same create key -> the server returns the SAME payment; the capture key is again capture-<id>.
      const retry = http.expectOne('/api/v1/payments');
      expect(keyOf(retry)).toBe(payKey);
      retry.flush(payment('Created'), { status: 200, statusText: 'OK' });
      await settle(fixture);
      expect(keyOf(http.expectOne('/api/v1/payments/p1/capture'))).toBe('capture-p1');
    });

    it('takes a new key when the user corrects the amount after a failed attempt', async () => {
      const fixture = await render();

      await submit(fixture, '30', 'order-1');
      const first = http.expectOne('/api/v1/payments');
      const firstKey = keyOf(first);
      first.error(new ProgressEvent('error'));
      await settle(fixture);

      await submit(fixture, '35');
      const second = http.expectOne('/api/v1/payments');

      expect(keyOf(second)).not.toBe(firstKey);
      second.error(new ProgressEvent('error'));
    });
  });

  describe('with several accounts', () => {
    const two = [account(10, 'a1'), account(20, 'a2', 'EUR')];

    it('asks which account to pay from and will not guess', async () => {
      const fixture = await render(two);

      await submit(fixture, '5', 'order-1');

      expect(el(fixture).querySelector('#pay-account-error')?.textContent).toContain('Choose an account');
      expect(el(fixture).querySelector('#pay-account')!.getAttribute('aria-describedby')).toBe('pay-account-error');
      http.expectNone('/api/v1/payments');
    });

    it('pays from the chosen account', async () => {
      const fixture = await render(two);
      const select = el(fixture).querySelector<HTMLSelectElement>('#pay-account')!;
      select.value = 'a2';
      select.dispatchEvent(new Event('change'));

      await submit(fixture, '5', 'order-1');

      const create = http.expectOne('/api/v1/payments');
      expect(create.request.body.accountId).toBe('a2');
      create.error(new ProgressEvent('error'));
    });
  });

  it('keeps its live regions in the DOM so assistive technology announces them', async () => {
    const fixture = await render();

    expect(el(fixture).querySelector('[role="status"].result')).not.toBeNull();
    expect(el(fixture).querySelector('[role="alert"].form-error')).not.toBeNull();
  });
});
