import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';

import { provideAuthStub } from '../../testing/auth-testing';
import { WalletPage } from './wallet-page';

const account = (balance: number, id = 'a1') => ({ id, currency: 'USD', balance, createdAtUtc: '2026-01-01T00:00:00Z' });

describe('WalletPage', () => {
  let http: HttpTestingController;

  async function render(accounts: unknown[] | 'error' = [account(70)]) {
    TestBed.configureTestingModule({
      imports: [WalletPage],
      providers: [provideHttpClient(), provideHttpClientTesting(), provideAuthStub(true).provider],
    });
    http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(WalletPage);
    fixture.detectChanges();

    const load = http.expectOne('/api/v1/accounts');
    if (accounts === 'error') {
      load.flush({}, { status: 500, statusText: 'Server Error' });
    } else {
      load.flush(accounts);
    }
    await settle(fixture);
    return fixture;
  }

  async function settle(fixture: ComponentFixture<WalletPage>) {
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
  }

  const el = (fixture: ComponentFixture<WalletPage>) => fixture.nativeElement as HTMLElement;
  const text = (fixture: ComponentFixture<WalletPage>) => el(fixture).textContent?.replace(/\s+/g, ' ') ?? '';
  const amountInput = (fixture: ComponentFixture<WalletPage>) => el(fixture).querySelector<HTMLInputElement>('#fund-amount')!;

  async function submitFund(fixture: ComponentFixture<WalletPage>, amount?: string) {
    if (amount !== undefined) {
      amountInput(fixture).value = amount;
      amountInput(fixture).dispatchEvent(new Event('input'));
    }
    el(fixture).querySelector('form')!.dispatchEvent(new Event('submit'));
    await settle(fixture);
  }

  afterEach(() => http.verify());

  describe('loading', () => {
    it('shows a loading message until the accounts arrive', () => {
      TestBed.configureTestingModule({
        imports: [WalletPage],
        providers: [provideHttpClient(), provideHttpClientTesting(), provideAuthStub(true).provider],
      });
      http = TestBed.inject(HttpTestingController);
      const fixture = TestBed.createComponent(WalletPage);

      fixture.detectChanges();

      expect(text(fixture)).toContain('Loading your accounts');
      http.expectOne('/api/v1/accounts').flush([]);
    });

    it('offers a retry when loading fails, in an alert', async () => {
      const fixture = await render('error');

      const alert = el(fixture).querySelector('.panel[role="alert"]')!;
      expect(alert.textContent).toContain('Could not load your accounts');
      alert.querySelector('button')!.click();
      http.expectOne('/api/v1/accounts').flush([account(70)]);
      await settle(fixture);

      expect(text(fixture)).toContain('$70.00');
    });
  });

  describe('with no account yet', () => {
    it('invites the user to open one', async () => {
      const fixture = await render([]);

      expect(el(fixture).querySelector('h2')?.textContent).toBe('Open your account');
      expect(el(fixture).querySelector('form')).toBeNull();
    });

    it('opens a USD account and then shows it, with a confirmation', async () => {
      const fixture = await render([]);

      el(fixture).querySelector<HTMLButtonElement>('section button')!.click();
      const request = http.expectOne('/api/v1/accounts');
      expect(request.request.method).toBe('POST');
      expect(request.request.body).toEqual({ currency: 'USD' });
      request.flush(account(0));
      await settle(fixture);

      expect(text(fixture)).toContain('Your accounts');
      expect(text(fixture)).toContain('$0.00');
      expect(el(fixture).querySelector('.notice')?.textContent).toContain('Your USD account is ready');
    });

    it('shows why opening failed', async () => {
      const fixture = await render([]);

      el(fixture).querySelector<HTMLButtonElement>('section button')!.click();
      http.expectOne('/api/v1/accounts').flush({ detail: 'Currency not supported.' }, { status: 400, statusText: 'Bad Request' });
      await settle(fixture);

      expect(el(fixture).querySelector('.form-error')?.textContent).toContain('Currency not supported.');
    });
  });

  describe('with an account', () => {
    it('shows the balance formatted as money, with a screen-reader label', async () => {
      const fixture = await render([account(1234.5)]);

      expect(el(fixture).querySelector('.balance')?.textContent?.replace(/\s+/g, ' ').trim()).toBe('Balance: $1,234.50');
      expect(el(fixture).querySelector('.balance .visually-hidden')?.textContent).toContain('Balance');
    });

    it('labels the top-up as a simulation', async () => {
      const fixture = await render();

      expect(text(fixture)).toContain('Simulation only');
      expect(text(fixture)).toContain('No real money moves');
    });

    it('adds funds with an Idempotency-Key, then shows the new balance and a confirmation', async () => {
      const fixture = await render([account(70)]);

      await submitFund(fixture, '25.50');
      const request = http.expectOne('/api/v1/accounts/a1/fund');
      expect(request.request.body).toEqual({ amount: 25.5 });
      expect(request.request.headers.get('Idempotency-Key')).toBeTruthy();
      request.flush({ balance: 95.5 });
      await settle(fixture);

      expect(text(fixture)).toContain('$95.50');
      expect(el(fixture).querySelector('.notice')?.textContent).toContain('Added $25.50. New balance $95.50.');
    });

    it('defaults to 100', async () => {
      const fixture = await render();

      expect(amountInput(fixture).value).toBe('100');
    });

    it.each([
      ['', 'Enter an amount.'],
      ['0', 'greater than zero'],
      ['-5', 'greater than zero'],
      ['abc', 'greater than zero'],
      ['10.005', 'two decimal places'],
      ['1000.01', 'at most $1,000.00'],
    ])('rejects "%s" with a message tied to the field and sends nothing', async (value, expected) => {
      const fixture = await render();

      await submitFund(fixture, value);

      const error = el(fixture).querySelector('#fund-amount-error');
      expect(error?.textContent).toContain(expected);
      expect(amountInput(fixture).getAttribute('aria-invalid')).toBe('true');
      expect(amountInput(fixture).getAttribute('aria-describedby')).toBe('fund-amount-error');
      http.expectNone('/api/v1/accounts/a1/fund');
    });

    it('disables the button while the request is in flight, so a double click cannot add twice', async () => {
      const fixture = await render();

      await submitFund(fixture, '10');

      const button = el(fixture).querySelector<HTMLButtonElement>('form button[type="submit"]')!;
      expect(button.disabled).toBe(true);
      expect(button.textContent).toContain('Adding');
      http.expectOne('/api/v1/accounts/a1/fund').flush({ balance: 80 });
    });

    it('shows the server\'s reason when funding is refused, and re-enables the form', async () => {
      const fixture = await render();

      await submitFund(fixture, '10');
      http.expectOne('/api/v1/accounts/a1/fund').flush({ detail: 'Amount must be between 0 and 1000.' }, { status: 400, statusText: 'Bad Request' });
      await settle(fixture);

      expect(el(fixture).querySelector('.form-error')?.textContent).toContain('Amount must be between');
      expect(el(fixture).querySelector<HTMLButtonElement>('form button[type="submit"]')!.disabled).toBe(false);
    });

    describe('idempotency keys', () => {
      const keyOf = (request: { request: { headers: { get(name: string): string | null } } }) =>
        request.request.headers.get('Idempotency-Key');

      it('reuses the key when the outcome was unknown (network drop), so the server can recognise a replay', async () => {
        const fixture = await render();

        await submitFund(fixture, '10');
        const first = http.expectOne('/api/v1/accounts/a1/fund');
        const firstKey = keyOf(first);
        first.error(new ProgressEvent('error'));
        await settle(fixture);

        await submitFund(fixture);
        const retry = http.expectOne('/api/v1/accounts/a1/fund');

        expect(keyOf(retry)).toBe(firstKey);
        retry.flush({ balance: 80 });
      });

      it('takes a new key after a definite refusal, because the next attempt is a new request', async () => {
        const fixture = await render();

        await submitFund(fixture, '10');
        const first = http.expectOne('/api/v1/accounts/a1/fund');
        const firstKey = keyOf(first);
        first.flush({}, { status: 400, statusText: 'Bad Request' });
        await settle(fixture);

        await submitFund(fixture);
        const second = http.expectOne('/api/v1/accounts/a1/fund');

        expect(keyOf(second)).not.toBe(firstKey);
        second.flush({ balance: 80 });
      });

      it('takes a new key once funding succeeded, so adding the same amount again really adds it again', async () => {
        const fixture = await render();

        await submitFund(fixture, '10');
        const first = http.expectOne('/api/v1/accounts/a1/fund');
        const firstKey = keyOf(first);
        first.flush({ balance: 80 });
        await settle(fixture);

        await submitFund(fixture);
        const second = http.expectOne('/api/v1/accounts/a1/fund');

        expect(keyOf(second)).not.toBe(firstKey);
        second.flush({ balance: 90 });
      });

      it('takes a new key when the amount is changed between attempts', async () => {
        const fixture = await render();

        await submitFund(fixture, '10');
        const first = http.expectOne('/api/v1/accounts/a1/fund');
        const firstKey = keyOf(first);
        first.error(new ProgressEvent('error'));
        await settle(fixture);

        await submitFund(fixture, '20');
        const second = http.expectOne('/api/v1/accounts/a1/fund');

        expect(keyOf(second)).not.toBe(firstKey);
        second.flush({ balance: 90 });
      });
    });

    it('has live regions in the DOM from the start so assistive technology announces them', async () => {
      const fixture = await render();

      expect(el(fixture).querySelector('[role="status"].notice')).not.toBeNull();
      expect(el(fixture).querySelector('[role="alert"].form-error')).not.toBeNull();
    });
  });

  describe('with several accounts', () => {
    const two = [account(10, 'a1'), { ...account(20, 'a2'), currency: 'EUR' }];

    it('asks which account to fund and refuses to guess', async () => {
      const fixture = await render(two);

      await submitFund(fixture, '10');

      expect(el(fixture).querySelector('#fund-account-error')?.textContent).toContain('Choose an account');
      http.expectNone('/api/v1/accounts/a1/fund');
      http.expectNone('/api/v1/accounts/a2/fund');
    });

    it('funds the chosen account', async () => {
      const fixture = await render(two);
      const select = el(fixture).querySelector<HTMLSelectElement>('#fund-account')!;
      select.value = 'a2';
      select.dispatchEvent(new Event('change'));

      await submitFund(fixture, '10');

      http.expectOne('/api/v1/accounts/a2/fund').flush({ balance: 30 });
      await settle(fixture);
      expect(text(fixture)).toContain('€30.00');
    });
  });
});
