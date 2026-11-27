import { request } from '@playwright/test';

/**
 * Warms the stack before any test runs. The first request to each service pays one-off costs (JIT compilation,
 * building the EF Core model, opening the first database connection, a cold DNS lookup in the proxy) that can run
 * to several seconds - long enough to make whichever test happens to go first look broken. Doing one full journey
 * up front (register, open an account, fund, create and capture a payment) means every test measures the product,
 * not the cold start.
 */
export default async function globalSetup(): Promise<void> {
  const baseURL = process.env['E2E_BASE_URL'] ?? 'http://localhost:4200';
  const api = await request.newContext({ baseURL });
  const email = `e2e-warmup-${Date.now()}@example.com`;
  const password = 'a-long-enough-password';

  const json = { headers: { 'content-type': 'application/json' } };
  const check = async (step: string, response: Awaited<ReturnType<typeof api.post>>) => {
    if (!response.ok()) {
      throw new Error(`warm-up step "${step}" failed: ${response.status()} ${await response.text()}`);
    }
    return response;
  };

  await check('register', await api.post('/api/v1/auth/register', { ...json, data: { email, password } }));
  const login = await check('login', await api.post('/api/v1/auth/login', { ...json, data: { email, password } }));
  const { accessToken } = (await login.json()) as { accessToken: string };
  const auth = { headers: { ...json.headers, authorization: `Bearer ${accessToken}` } };

  const account = await check('open account', await api.post('/api/v1/accounts', { ...auth, data: { currency: 'USD' } }));
  const { id: accountId } = (await account.json()) as { id: string };
  await check('fund', await api.post(`/api/v1/accounts/${accountId}/fund`, {
    headers: { ...auth.headers, 'idempotency-key': `warmup-fund-${Date.now()}` },
    data: { amount: 10 },
  }));
  const payment = await check('create payment', await api.post('/api/v1/payments', {
    headers: { ...auth.headers, 'idempotency-key': `warmup-pay-${Date.now()}` },
    data: { accountId, amount: 1, reference: 'warm-up' },
  }));
  const { id: paymentId } = (await payment.json()) as { id: string };
  await check('capture', await api.post(`/api/v1/payments/${paymentId}/capture`, {
    headers: { ...auth.headers, 'idempotency-key': `warmup-capture-${paymentId}` },
  }));

  await api.dispose();
}
