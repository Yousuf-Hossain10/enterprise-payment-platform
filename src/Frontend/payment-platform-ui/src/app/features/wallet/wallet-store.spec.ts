import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { firstValueFrom } from 'rxjs';

import { NotificationService } from '../../core/notifications/notification.service';
import { provideAuthStub } from '../../testing/auth-testing';
import { WalletStore } from './wallet-store';

const account = (id: string, balance: number, currency = 'USD') => ({
  id,
  currency,
  balance,
  createdAtUtc: '2026-01-01T00:00:00Z',
});

describe('WalletStore', () => {
  let store: WalletStore;
  let http: HttpTestingController;
  let auth: ReturnType<typeof provideAuthStub>['stub'];

  beforeEach(() => {
    const stub = provideAuthStub(true);
    auth = stub.stub;
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), stub.provider] });
    store = TestBed.inject(WalletStore);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('starts idle and empty', () => {
    expect(store.status()).toBe('idle');
    expect(store.accounts()).toEqual([]);
    expect(store.hasAccounts()).toBe(false);
  });

  it('loads the accounts', () => {
    store.load();
    expect(store.status()).toBe('loading');

    http.expectOne('/api/v1/accounts').flush([account('a1', 70)]);

    expect(store.status()).toBe('ready');
    expect(store.accounts()).toEqual([account('a1', 70)]);
    expect(store.hasAccounts()).toBe(true);
  });

  it('reports a failed load with a message and no accounts', () => {
    store.load();

    http.expectOne('/api/v1/accounts').flush({ detail: 'Wallet is down.' }, { status: 503, statusText: 'Service Unavailable' });

    expect(store.status()).toBe('error');
    expect(store.error()).toMatch(/temporarily unavailable/i);
  });

  it('keeps showing the previous accounts while refreshing, so a refresh never blanks the page', () => {
    store.load();
    http.expectOne('/api/v1/accounts').flush([account('a1', 70)]);

    store.load();

    expect(store.status()).toBe('loading');
    expect(store.accounts()).toEqual([account('a1', 70)]);
    http.expectOne('/api/v1/accounts').flush([account('a1', 80)]);
    expect(store.accounts()[0].balance).toBe(80);
  });

  it('adds an opened account to the store', async () => {
    const done = firstValueFrom(store.open('USD'));
    http.expectOne('/api/v1/accounts').flush(account('a1', 0));
    await done;

    expect(store.accounts()).toEqual([account('a1', 0)]);
    expect(store.status()).toBe('ready');
  });

  it('does not duplicate an account when opening returns one it already holds', async () => {
    store.load();
    http.expectOne('/api/v1/accounts').flush([account('a1', 50)]);

    const done = firstValueFrom(store.open('USD'));
    http.expectOne('/api/v1/accounts').flush(account('a1', 50));
    await done;

    expect(store.accounts()).toHaveLength(1);
  });

  it('reflects the new balance in the store when funds are added', async () => {
    store.load();
    http.expectOne('/api/v1/accounts').flush([account('a1', 0), account('a2', 5, 'EUR')]);

    const done = firstValueFrom(store.fund('a1', 100, 'key'));
    http.expectOne('/api/v1/accounts/a1/fund').flush({ balance: 100 });
    await done;

    expect(store.accounts().map((a) => a.balance)).toEqual([100, 5]);
  });

  it('refreshes quietly after a payment, and keeps the last known balances if that fails', () => {
    store.load();
    http.expectOne('/api/v1/accounts').flush([account('a1', 100)]);

    store.refreshQuietly();
    http.expectOne('/api/v1/accounts').flush([account('a1', 70)]);
    expect(store.accounts()[0].balance).toBe(70);

    store.refreshQuietly();
    http.expectOne('/api/v1/accounts').error(new ProgressEvent('error'));
    expect(store.accounts()[0].balance).toBe(70);
    expect(store.status()).toBe('ready');
    // Never silent: a stale balance after a payment would otherwise look like the truth.
    expect(TestBed.inject(NotificationService).toasts().map((t) => t.message)).toEqual([
      "Couldn't refresh your balances - the amounts shown may be out of date.",
    ]);
  });

  it('forgets everything the moment the user signs out, so the next person never sees these balances', () => {
    store.load();
    http.expectOne('/api/v1/accounts').flush([account('a1', 70)]);
    TestBed.tick();
    expect(store.hasAccounts()).toBe(true);

    auth.setSignedIn(false);
    TestBed.tick();

    expect(store.accounts()).toEqual([]);
    expect(store.status()).toBe('idle');
    expect(store.error()).toBeNull();
  });

  it('surfaces an open failure to the caller unchanged', async () => {
    const done = firstValueFrom(store.open('USD')).catch((e: unknown) => e);
    http.expectOne('/api/v1/accounts').flush({}, { status: 400, statusText: 'Bad Request' });

    expect(await done).toBeInstanceOf(HttpErrorResponse);
    expect(store.accounts()).toEqual([]);
  });
});
