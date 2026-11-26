import { AttemptKey, newId } from './attempt-key';

describe('AttemptKey', () => {
  let counter = 0;
  const create = () => new AttemptKey(() => `key-${++counter}`);

  beforeEach(() => (counter = 0));

  it('reuses the key for a retry of the same intent, so the server can recognise a replay', () => {
    const key = create();

    const first = key.forIntent('acct|30|order-1');
    const retry = key.forIntent('acct|30|order-1');

    expect(retry).toBe(first);
  });

  it('issues a new key when the user changes what they are asking for', () => {
    const key = create();

    const first = key.forIntent('acct|30|order-1');
    const corrected = key.forIntent('acct|35|order-1');

    expect(corrected).not.toBe(first);
  });

  it('issues a new key once an attempt has a definite outcome, even for an identical request', () => {
    const key = create();

    const first = key.forIntent('acct|30|order-1');
    key.settle();
    const next = key.forIntent('acct|30|order-1');

    // Paying the same amount for the same thing again, after the first went through, is a NEW payment.
    expect(next).not.toBe(first);
  });

  it('tracks only the latest intent: going back to an earlier one is also new', () => {
    const key = create();

    const a = key.forIntent('a');
    key.forIntent('b');
    const aAgain = key.forIntent('a');

    expect(aAgain).not.toBe(a);
  });
});

describe('newId', () => {
  it('produces distinct, UUID-shaped identifiers', () => {
    const a = newId();
    const b = newId();

    expect(a).not.toBe(b);
    expect(a).toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/);
  });
});
