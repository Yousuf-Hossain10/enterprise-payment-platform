import { AbstractControl, ValidationErrors, ValidatorFn } from '@angular/forms';

/** Formats an amount for display in its currency ("$70.00"). Display only - never parse this back. */
export function formatMoney(amount: number, currency: string): string {
  try {
    return new Intl.NumberFormat('en-US', { style: 'currency', currency }).format(amount);
  } catch {
    // An unrecognised currency code must not break the page; show the plain number and the code.
    return `${amount.toFixed(2)} ${currency}`;
  }
}

/**
 * Validates a money amount typed by a person: a number greater than zero with at most two decimal places
 * (cents), and optionally no larger than `max`. Rejecting a third decimal place up front matters because the
 * backend stores exact decimals - silently rounding "10.005" would move a different amount of money than the
 * user typed.
 */
export function moneyAmount(max?: number): ValidatorFn {
  return (control: AbstractControl): ValidationErrors | null => {
    const raw = control.value;
    if (raw === null || raw === undefined || raw === '') {
      return null; // emptiness is `required`'s job
    }

    const text = String(raw).trim();
    const value = Number(text);
    if (!Number.isFinite(value) || value <= 0) {
      return { amountPositive: true };
    }
    if (!/^\d+(\.\d{1,2})?$/.test(text)) {
      return { amountPrecision: true };
    }
    if (max !== undefined && value > max) {
      return { amountMax: { max } };
    }
    return null;
  };
}
