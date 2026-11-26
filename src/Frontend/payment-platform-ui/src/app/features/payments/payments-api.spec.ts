import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { firstValueFrom } from 'rxjs';

import { PaymentsApi } from './payments-api';

describe('PaymentsApi', () => {
  let api: PaymentsApi;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    api = TestBed.inject(PaymentsApi);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('creates a payment with an Idempotency-Key', async () => {
    const done = firstValueFrom(api.create('a1', 30, 'order-1', 'pay-key'));

    const request = http.expectOne('/api/v1/payments');
    expect(request.request.method).toBe('POST');
    expect(request.request.body).toEqual({ accountId: 'a1', amount: 30, reference: 'order-1' });
    expect(request.request.headers.get('Idempotency-Key')).toBe('pay-key');
    request.flush({ id: 'p1', status: 'Created' });

    expect((await done).id).toBe('p1');
  });

  it('captures a payment with an Idempotency-Key and no body', async () => {
    const done = firstValueFrom(api.capture('p1', 'capture-p1'));

    const request = http.expectOne('/api/v1/payments/p1/capture');
    expect(request.request.method).toBe('POST');
    expect(request.request.headers.get('Idempotency-Key')).toBe('capture-p1');
    request.flush({ id: 'p1', status: 'Captured' });

    expect((await done).status).toBe('Captured');
  });
});
