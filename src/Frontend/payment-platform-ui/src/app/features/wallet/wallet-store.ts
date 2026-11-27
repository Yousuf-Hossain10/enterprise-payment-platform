import { Injectable, computed, effect, inject, signal } from '@angular/core';
import { Observable, tap } from 'rxjs';

import { AuthService } from '../../core/auth/auth.service';
import { NotificationService } from '../../core/notifications/notification.service';
import { messageFromError } from '../../core/problem-details';
import { Account, WalletApi } from './wallet-api';

export type WalletStatus = 'idle' | 'loading' | 'ready' | 'error';

/** The most that can be added in one top-up; mirrors the server's limit (it enforces it regardless). */
export const FUND_MAX = 1000;

/**
 * The signed-in user's accounts, held once and shared. The wallet page and the payment form both need the
 * same balances, and a payment changes one - so they read this store rather than each fetching their own copy
 * that could disagree. State is signals, set only through the methods below.
 *
 * Cleared the moment the user signs out: accounts belong to a person, and the next person to sign in on this
 * tab must never briefly see the previous one's balances.
 */
@Injectable({ providedIn: 'root' })
export class WalletStore {
  private readonly api = inject(WalletApi);
  private readonly notifications = inject(NotificationService);

  private readonly accountsState = signal<Account[]>([]);
  private readonly statusState = signal<WalletStatus>('idle');
  private readonly errorState = signal<string | null>(null);

  readonly accounts = this.accountsState.asReadonly();
  readonly status = this.statusState.asReadonly();
  readonly error = this.errorState.asReadonly();
  readonly hasAccounts = computed(() => this.accountsState().length > 0);

  constructor() {
    const auth = inject(AuthService);
    effect(() => {
      if (!auth.isAuthenticated()) {
        this.reset();
      }
    });
  }

  /** Fetches the accounts. Keeps showing the previous ones while refreshing, so a refresh never blanks the page. */
  load(): void {
    this.statusState.set('loading');
    this.errorState.set(null);

    this.api.list().subscribe({
      next: (accounts) => {
        this.accountsState.set(accounts);
        this.statusState.set('ready');
      },
      error: (error: unknown) => {
        this.errorState.set(messageFromError(error, 'Could not load your accounts.'));
        this.statusState.set('error');
      },
    });
  }

  /** Opens the account (idempotent server-side) and puts it in the store. */
  open(currency: string): Observable<Account> {
    return this.api.open(currency).pipe(
      tap((account) => {
        const others = this.accountsState().filter((a) => a.id !== account.id);
        this.accountsState.set([...others, account]);
        this.statusState.set('ready');
      }),
    );
  }

  /** Adds test funds and reflects the new balance immediately. */
  fund(accountId: string, amount: number, idempotencyKey: string): Observable<number> {
    return this.api.fund(accountId, amount, idempotencyKey).pipe(tap((balance) => this.applyBalance(accountId, balance)));
  }

  applyBalance(accountId: string, balance: number): void {
    this.accountsState.update((accounts) => accounts.map((a) => (a.id === accountId ? { ...a, balance } : a)));
  }

  /** Re-reads one balance from the server's list (used after a payment, whose response carries no balance). */
  refreshQuietly(): void {
    this.api.list().subscribe({
      next: (accounts) => this.accountsState.set(accounts),
      // Keep the last known balances, but say so: after a payment, a silently stale balance would look like truth.
      error: () => this.notifications.info("Couldn't refresh your balances - the amounts shown may be out of date."),
    });
  }

  private reset(): void {
    this.accountsState.set([]);
    this.statusState.set('idle');
    this.errorState.set(null);
  }
}
