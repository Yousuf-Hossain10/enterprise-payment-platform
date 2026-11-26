import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { switchMap } from 'rxjs';

import { AttemptKey } from '../../core/attempt-key';
import { messageFromError } from '../../core/problem-details';
import { formatMoney, moneyAmount } from '../../shared/money';
import { WalletStore } from '../wallet/wallet-store';
import { Payment, PaymentsApi } from './payments-api';

@Component({
  selector: 'app-payments-page',
  imports: [ReactiveFormsModule, RouterLink],
  templateUrl: './payments-page.html',
  styleUrl: './payments-page.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class PaymentsPage implements OnInit {
  private readonly payments = inject(PaymentsApi);
  protected readonly store = inject(WalletStore);
  protected readonly format = formatMoney;

  protected readonly submitting = signal(false);
  /** The payment that just went through, shown as a confirmation. */
  protected readonly captured = signal<Payment | null>(null);
  /** Why the last attempt did not go through. */
  protected readonly failure = signal<string | null>(null);

  protected readonly form = inject(FormBuilder).nonNullable.group({
    accountId: ['', Validators.required],
    amount: ['', [Validators.required, moneyAmount()]],
    reference: ['', [Validators.required, Validators.maxLength(100)]],
  });

  private readonly attempt = new AttemptKey();

  ngOnInit(): void {
    this.store.load();
  }

  protected balanceOf(accountId: string): number | null {
    return this.store.accounts().find((a) => a.id === accountId)?.balance ?? null;
  }

  protected currencyOf(accountId: string): string {
    return this.store.accounts().find((a) => a.id === accountId)?.currency ?? 'USD';
  }

  protected pay(): void {
    // A single account is the common case: select it for the user rather than make them choose from one.
    if (!this.form.controls.accountId.value && this.store.accounts().length === 1) {
      this.form.controls.accountId.setValue(this.store.accounts()[0].id);
    }

    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }

    const { accountId, amount, reference } = this.form.getRawValue();
    const value = Number(amount);
    // One key per intent: a retry after an unknown outcome (the network dropped) must be recognised by the
    // server as a replay of the same payment, while a corrected form is a new payment with a new key.
    const key = this.attempt.forIntent(`${accountId}|${amount}|${reference}`);

    this.submitting.set(true);
    this.captured.set(null);
    this.failure.set(null);

    this.payments
      .create(accountId, value, reference, `pay-${key}`)
      // Capture's key is derived from the payment id, so repeating the capture (a retry) can never debit twice.
      .pipe(switchMap((payment) => this.payments.capture(payment.id, `capture-${payment.id}`)))
      .subscribe({
        next: (payment) => {
          this.submitting.set(false);
          this.attempt.settle();
          this.captured.set(payment);
          this.form.reset({ accountId, amount: '', reference: '' });
          this.store.refreshQuietly();
        },
        error: (error: unknown) => {
          this.submitting.set(false);
          // 4xx is a definite answer (validation, the wallet said no): the next submit is a new intent.
          // Anything else - network drop, gateway 502 - leaves the outcome unknown, so the key is kept.
          if (isDefiniteRefusal(error)) {
            this.attempt.settle();
            this.store.refreshQuietly();
          }
          this.failure.set(messageFromError(error, 'The payment could not be completed. Please try again.'));
        },
      });
  }

  protected retryLoad(): void {
    this.store.load();
  }
}

function isDefiniteRefusal(error: unknown): boolean {
  const status = (error as { status?: unknown } | null)?.status;
  return typeof status === 'number' && status >= 400 && status < 500;
}
