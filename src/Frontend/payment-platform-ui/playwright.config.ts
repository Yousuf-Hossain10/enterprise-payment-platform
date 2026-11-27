import path from 'node:path';
import { defineConfig } from '@playwright/test';

/**
 * End-to-end tests drive the real stack through a real browser: the Angular app, the gateway, and the Identity,
 * Wallet and Payment services against the real Postgres and RabbitMQ from `docker compose up -d`. Nothing is
 * mocked - that is the point of the suite.
 *
 * Every service is configured purely through environment variables (below), so the suite runs on a fresh clone
 * with no gitignored appsettings.Development.json. `npm run e2e` first builds and migrates (e2e/prepare.mjs).
 *
 * The browser is the Microsoft Edge already installed on the machine (channel 'msedge'), so no browser download is
 * needed; set E2E_CHANNEL=chrome, or E2E_CHANNEL=chromium to use Playwright's own Chromium (after
 * `npx playwright install chromium`, as CI does).
 *
 * E2E_EXTERNAL_STACK=1 runs the suite against a stack that is ALREADY up - the full Compose stack, with the packaged
 * frontend image (nginx and its Content-Security-Policy) in front - instead of starting the services itself. That is
 * what CI does (.github/workflows/frontend.yml), and it is the only mode in which the CSP tests do not skip.
 * E2E_BASE_URL overrides where the app is served (default http://localhost:4200).
 */
const externalStack = process.env['E2E_EXTERNAL_STACK'] === '1';
const channelSetting = process.env['E2E_CHANNEL'] ?? 'msedge';
const repoRoot = path.resolve(__dirname, '..', '..', '..');
const services = path.join(repoRoot, 'src', 'Services');
const db = (name: string) => `Host=localhost;Port=34567;Database=${name};Username=payment_platform;Password=local-dev-payment-platform`;
const rabbit = { RabbitMq__HostName: 'localhost', RabbitMq__Port: '35672' };

function dotnetService(project: string, port: number, env: Record<string, string> = {}) {
  return {
    command: `dotnet run --no-build --no-launch-profile --project ${project}`,
    url: `http://localhost:${port}/health/ready`,
    reuseExistingServer: !process.env['CI'],
    timeout: 120_000,
    env: { ASPNETCORE_ENVIRONMENT: 'Development', ASPNETCORE_URLS: `http://localhost:${port}`, ...env },
  };
}

export default defineConfig({
  testDir: './e2e/tests',
  // One full journey before the first test, so cold-start costs are not charged to whichever test goes first.
  globalSetup: './e2e/global-setup.ts',
  // One user journey after another: the tests share one database and money-moving state is easier to reason
  // about when only one test at a time is acting on it.
  workers: 1,
  fullyParallel: false,
  retries: process.env['CI'] ? 1 : 0,
  reporter: process.env['CI'] ? [['list'], ['github'], ['html', { open: 'never' }]] : [['list'], ['html', { open: 'never' }]],
  timeout: 60_000,
  expect: { timeout: 10_000 },
  use: {
    baseURL: process.env['E2E_BASE_URL'] ?? 'http://localhost:4200',
    channel: channelSetting === 'chromium' ? undefined : channelSetting,
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
  },
  webServer: externalStack ? undefined : [
    dotnetService(path.join(services, 'Identity', 'Identity.Api'), 5182, {
      ConnectionStrings__IdentityDb: db('identity'),
      // The suite signs in far more often than a person would; production keeps the real limit (5 per minute).
      LoginRateLimit__PermitLimit: '100000',
    }),
    dotnetService(path.join(services, 'Wallet', 'Wallet.Api'), 5107, {
      ConnectionStrings__WalletDb: db('wallet'),
      ...rabbit,
    }),
    dotnetService(path.join(services, 'Payment', 'Payment.Api'), 5019, {
      ConnectionStrings__PaymentDb: db('payment'),
      WalletClient__BaseUrl: 'http://localhost:5107',
      ...rabbit,
    }),
    dotnetService(path.join(repoRoot, 'src', 'Gateway', 'Gateway.Api'), 5227, {
      ReverseProxy__Clusters__identity__Destinations__primary__Address: 'http://localhost:5182',
      ReverseProxy__Clusters__wallet__Destinations__primary__Address: 'http://localhost:5107',
      ReverseProxy__Clusters__payment__Destinations__primary__Address: 'http://localhost:5019',
    }),
    {
      // The dev server proxies /api to the gateway (proxy.conf.json), so the browser sees a single origin.
      command: 'npm start -- --port 4200',
      url: 'http://localhost:4200',
      reuseExistingServer: !process.env['CI'],
      timeout: 120_000,
    },
  ],
});
