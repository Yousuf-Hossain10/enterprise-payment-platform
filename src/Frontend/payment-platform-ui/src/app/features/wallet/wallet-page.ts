import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';

import { AttemptKey } from '../../core/attempt-key';
import { messageFromError } from '../../core/problem-details';
import { formatMoney, moneyAmount } from '../../shared/money';
import { FUND_MAX, WalletStore } from './wallet-store';

@Component({
  selector: 'app-wallet-page',
  imports: [ReactiveFormsModule],
  templateUrl: './wallet-page.html',
  styleUrl: './wallet-page.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class WalletPage implements OnInit {
  protected readonly store = inject(WalletStore);
  protected readonly format = formatMoney;
  protected readonly fundMax = FUND_MAX;

  protected readonly opening = signal(false);
  protected readonly funding = signal(false);
  /** A short success message, announced politely to assistive technology. */
  protected readonly notice = signal<string | null>(null);
  /** A failed action's message, announced assertively. */
  protected readonly actionError = signal<string | null>(null);

  protected readonly fundForm = inject(FormBuilder).nonNullable.group({
    accountId: ['', Validators.required],
    amount: ['100', [Validators.required, moneyAmount(FUND_MAX)]],
  });

  private readonly fundKey = new AttemptKey();

  ngOnInit(): void {
    this.store.load();
  }

  protected openAccount(): void {
    this.opening.set(true);
    this.actionError.set(null);
    this.notice.set(null);

    this.store.open('USD').subscribe({
      next: (account) => {
        this.opening.set(false);
        this.fundForm.controls.accountId.setValue(account.id);
        this.notice.set('Your USD account is ready.');
      },
      error: (error: unknown) => {
        this.opening.set(false);
        this.actionError.set(messageFromError(error, 'Could not open the account. Please try again.'));
      },
    });
  }

  protected fund(): void {
    // A single account is the common case: pick it for the user rather than make them choose from one.
    if (!this.fundForm.controls.accountId.value && this.store.accounts().length === 1) {
      this.fundForm.controls.accountId.setValue(this.store.accounts()[0].id);
    }

    if (this.fundForm.invalid) {
      this.fundForm.markAllAsTouched();
      return;
    }

    const { accountId, amount } = this.fundForm.getRawValue();
    const account = this.store.accounts().find((a) => a.id === accountId);
    const value = Number(amount);

    this.funding.set(true);
    this.actionError.set(null);
    this.notice.set(null);

    this.store.fund(accountId, value, this.fundKey.forIntent(`${accountId}|${amount}`)).subscribe({
      next: (balance) => {
        this.funding.set(false);
        this.fundKey.settle();
        const currency = account?.currency ?? 'USD';
        this.notice.set(`Added ${formatMoney(value, currency)}. New balance ${formatMoney(balance, currency)}.`);
      },
      error: (error: unknown) => {
        this.funding.set(false);
        // A definite refusal (4xx) settles the attempt; an unknown outcome (network, 5xx) keeps the key so a
        // retry is recognised by the server as a replay rather than adding the money twice.
        if (isDefiniteRefusal(error)) {
          this.fundKey.settle();
        }
        this.actionError.set(messageFromError(error, 'Could not add funds. Please try again.'));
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
