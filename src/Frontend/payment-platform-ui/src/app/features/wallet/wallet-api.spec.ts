import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { firstValueFrom } from 'rxjs';

import { WalletApi } from './wallet-api';

describe('WalletApi', () => {
  let api: WalletApi;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    api = TestBed.inject(WalletApi);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('lists the accounts from the gateway origin', async () => {
    const done = firstValueFrom(api.list());

    const request = http.expectOne('/api/v1/accounts');
    expect(request.request.method).toBe('GET');
    request.flush([{ id: 'a1', currency: 'USD', balance: 10, createdAtUtc: '2026-01-01T00:00:00Z' }]);

    expect((await done)[0].id).toBe('a1');
  });

  it('opens an account in a currency', async () => {
    const done = firstValueFrom(api.open('USD'));

    const request = http.expectOne('/api/v1/accounts');
    expect(request.request.method).toBe('POST');
    expect(request.request.body).toEqual({ currency: 'USD' });
    request.flush({ id: 'a1', currency: 'USD', balance: 0, createdAtUtc: '2026-01-01T00:00:00Z' });

    expect((await done).currency).toBe('USD');
  });

  it('funds an account with an Idempotency-Key and resolves to the new balance', async () => {
    const done = firstValueFrom(api.fund('a1', 100, 'key-1'));

    const request = http.expectOne('/api/v1/accounts/a1/fund');
    expect(request.request.method).toBe('POST');
    expect(request.request.body).toEqual({ amount: 100 });
    expect(request.request.headers.get('Idempotency-Key')).toBe('key-1');
    request.flush({ balance: 250 });

    expect(await done).toBe(250);
  });

  it('has no way to debit: money only leaves an account through a payment', () => {
    expect(Object.getOwnPropertyNames(WalletApi.prototype)).not.toContain('debit');
  });
});
