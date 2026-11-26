import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, map } from 'rxjs';

import { API_BASE_URL } from '../../core/api-config';

export interface Account {
  id: string;
  currency: string;
  balance: number;
  createdAtUtc: string;
}

/** The wallet endpoints the gateway exposes. Debit is deliberately absent: money only leaves via a payment. */
@Injectable({ providedIn: 'root' })
export class WalletApi {
  private readonly http = inject(HttpClient);
  private readonly baseUrl = inject(API_BASE_URL);

  list(): Observable<Account[]> {
    return this.http.get<Account[]>(`${this.baseUrl}/accounts`);
  }

  /** Idempotent on the server: opening an account that already exists returns it. */
  open(currency: string): Observable<Account> {
    return this.http.post<Account>(`${this.baseUrl}/accounts`, { currency });
  }

  /** SIMULATION ONLY - adds test money to the caller's own account. Resolves to the new balance. */
  fund(accountId: string, amount: number, idempotencyKey: string): Observable<number> {
    return this.http
      .post<{ balance: number }>(
        `${this.baseUrl}/accounts/${accountId}/fund`,
        { amount },
        { headers: { 'Idempotency-Key': idempotencyKey } },
      )
      .pipe(map((response) => response.balance));
  }
}
