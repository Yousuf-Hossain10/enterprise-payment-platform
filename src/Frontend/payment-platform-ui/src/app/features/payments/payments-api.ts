import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';

import { API_BASE_URL } from '../../core/api-config';

export interface Payment {
  id: string;
  accountId: string;
  amount: number;
  reference: string;
  status: string;
  createdAtUtc: string;
  failureReason: string | null;
}

@Injectable({ providedIn: 'root' })
export class PaymentsApi {
  private readonly http = inject(HttpClient);
  private readonly baseUrl = inject(API_BASE_URL);

  create(accountId: string, amount: number, reference: string, idempotencyKey: string): Observable<Payment> {
    return this.http.post<Payment>(
      `${this.baseUrl}/payments`,
      { accountId, amount, reference },
      { headers: { 'Idempotency-Key': idempotencyKey } },
    );
  }

  /** Debits the payer's wallet and settles the payment. Repeating it with the same key is safe. */
  capture(paymentId: string, idempotencyKey: string): Observable<Payment> {
    return this.http.post<Payment>(`${this.baseUrl}/payments/${paymentId}/capture`, null, {
      headers: { 'Idempotency-Key': idempotencyKey },
    });
  }
}
