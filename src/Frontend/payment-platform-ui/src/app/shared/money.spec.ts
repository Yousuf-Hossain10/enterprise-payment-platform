import { FormControl } from '@angular/forms';

import { formatMoney, moneyAmount } from './money';

describe('formatMoney', () => {
  it('formats an amount in its currency', () => {
    expect(formatMoney(70, 'USD')).toBe('$70.00');
    expect(formatMoney(1234.5, 'USD')).toBe('$1,234.50');
    expect(formatMoney(0, 'USD')).toBe('$0.00');
  });

  it('does not break the page on a currency code the runtime does not know', () => {
    expect(formatMoney(12.5, 'XYZ')).toMatch(/12\.50/);
    expect(() => formatMoney(12.5, 'not-a-currency')).not.toThrow();
  });
});

describe('moneyAmount validator', () => {
  const check = (value: unknown, max?: number) => moneyAmount(max)(new FormControl(value));

  it.each(['1', '25', '25.5', '25.50', '0.01', '999.99', 7, 7.25])('accepts %s', (value) => {
    expect(check(value)).toBeNull();
  });

  it.each(['0', '-5', 'abc', '1e3x', 0, -1])('rejects %s as not a positive amount', (value) => {
    expect(check(value)).toEqual({ amountPositive: true });
  });

  it.each(['10.005', '1.234', '0.001'])('rejects %s: a third decimal place would be silently rounded by someone', (value) => {
    expect(check(value)).toEqual({ amountPrecision: true });
  });

  it('enforces the maximum, inclusively', () => {
    expect(check('1000', 1000)).toBeNull();
    expect(check('1000.01', 1000)).toEqual({ amountMax: { max: 1000 } });
  });

  it('leaves emptiness to the required validator', () => {
    expect(check('')).toBeNull();
    expect(check(null)).toBeNull();
    expect(check(undefined)).toBeNull();
  });
});
