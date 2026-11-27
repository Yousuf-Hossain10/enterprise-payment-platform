// Prepares everything the end-to-end suite needs that Playwright cannot start for itself:
//   1. the shared infrastructure must be running (docker compose up -d at the repo root),
//   2. the .NET solution must be built (the stack is started with `dotnet run --no-build`, because five
//      concurrent `dotnet run` builds of shared projects would fight over the same files),
//   3. each service's database must be migrated.
// Run via `npm run e2e`.
import { spawnSync } from 'node:child_process';
import net from 'node:net';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..', '..', '..');

function fail(message) {
  console.error(`\ne2e prepare failed: ${message}\n`);
  process.exit(1);
}

function reachable(port) {
  return new Promise((resolve) => {
    const socket = net.connect({ port, host: '127.0.0.1' });
    socket.once('connect', () => (socket.destroy(), resolve(true)));
    socket.once('error', () => resolve(false));
    socket.setTimeout(2000, () => (socket.destroy(), resolve(false)));
  });
}

function run(command, args, options = {}) {
  const result = spawnSync(command, args, { stdio: 'inherit', shell: process.platform === 'win32', ...options });
  if (result.status !== 0) {
    fail(`\`${command} ${args.join(' ')}\` exited with ${result.status}`);
  }
}

if (!(await reachable(34567)) || !(await reachable(35672))) {
  fail('Postgres (34567) and RabbitMQ (35672) are not reachable. Start the infrastructure first:  docker compose up -d');
}

console.log('==> Building the solution');
run('dotnet', ['build', path.join(root, 'PaymentPlatform.sln'), '--nologo', '-v', 'q']);

const owner = 'Username=payment_platform;Password=local-dev-payment-platform';
const services = [
  ['Identity', 'identity', 'IDENTITY_DB_CONNECTION'],
  ['Wallet', 'wallet', 'WALLET_DB_CONNECTION'],
  ['Payment', 'payment', 'PAYMENT_DB_CONNECTION'],
  ['Notification', 'notification', 'NOTIFICATION_DB_CONNECTION'],
  ['Audit', 'audit', 'AUDIT_DB_CONNECTION'],
];

for (const [service, database, variable] of services) {
  console.log(`==> Migrating ${database}`);
  run('dotnet', ['ef', 'database', 'update', '--no-build'], {
    cwd: path.join(root, 'src', 'Services', service, `${service}.Infrastructure`),
    env: { ...process.env, [variable]: `Host=localhost;Port=34567;Database=${database};${owner}` },
  });
}

console.log('==> Ready');
