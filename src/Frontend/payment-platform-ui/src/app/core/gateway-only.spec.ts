import { readFileSync, readdirSync } from 'node:fs';
import path from 'node:path';

/**
 * Phase 10's first Definition-of-Done line, enforced rather than asserted: the frontend talks ONLY to the gateway.
 * Every backend call is made against the relative API_BASE_URL ('/api/v1'), so the browser addresses its own
 * origin; the dev server proxies /api to the gateway (proxy.conf.json) and in the packaged stack the gateway is
 * reached at the same origin. If a service address or an absolute URL ever appears in application code, this fails -
 * which would mean either a call that bypasses the gateway (and its authentication, rate limiting and correlation
 * handling) or one that needs CORS configured on a service.
 */
function sourceFiles(directory: string): string[] {
  return readdirSync(directory, { withFileTypes: true }).flatMap((entry) => {
    const full = path.join(directory, entry.name);
    if (entry.isDirectory()) {
      return sourceFiles(full);
    }
    const isCode = /\.(ts|html)$/.test(entry.name);
    const isTest = /\.spec\.ts$/.test(entry.name) || full.includes(`${path.sep}testing${path.sep}`);
    return isCode && !isTest ? [full] : [];
  });
}

/** Removes comments: prose (for example an explanatory attacker URL) is not a call to anywhere. */
export function withoutComments(text: string): string {
  return text
    .replace(/\/\*[\s\S]*?\*\//g, '') // block and JSDoc comments
    .replace(/<!--[\s\S]*?-->/g, '') // HTML comments
    .replace(/^\s*\/\/.*$/gm, ''); // whole-line comments
}

const code = (file: string) => withoutComments(readFileSync(file, 'utf8'));
const hasAbsoluteUrl = (text: string) => /\bhttps?:\/\//i.test(text);

describe('the frontend talks only to the gateway', () => {
  const root = path.join(process.cwd(), 'src', 'app');
  const files = sourceFiles(root);

  it('finds the application source (guards against this test silently scanning nothing)', () => {
    expect(files.length).toBeGreaterThan(20);
    expect(files.some((f) => f.endsWith('auth.service.ts'))).toBe(true);
  });

  it('really does catch a violation, and really does ignore comments (so a clean scan means something)', () => {
    const commentOnly = ['// see http://example.com', '/** docs: https://example.com */', '<!-- http://example.com -->'].join('\n');
    const realCall = ['// fine', 'const x = fetch("http://wallet-service:8080/api");'].join('\n');

    expect(hasAbsoluteUrl(withoutComments(commentOnly))).toBe(false);
    expect(hasAbsoluteUrl(withoutComments(realCall))).toBe(true);
  });

  it('contains no absolute URLs in application code', () => {
    const offenders = files.filter((file) => hasAbsoluteUrl(code(file)));

    expect(offenders.map((f) => path.relative(root, f))).toEqual([]);
  });

  it.each(['localhost', '127.0.0.1', 'identity-service', 'wallet-service', 'payment-service', 'notification-service', 'audit-service'])(
    'never mentions the service address %s',
    (needle) => {
      const offenders = files.filter((file) => code(file).includes(needle));

      expect(offenders.map((f) => path.relative(root, f))).toEqual([]);
    },
  );

  it('never mentions a service port', () => {
    const offenders = files.filter((file) => /:5\d{3}\b/.test(code(file)));

    expect(offenders.map((f) => path.relative(root, f))).toEqual([]);
  });

  it('routes every API call through the single relative base URL', () => {
    const apiClients = files.filter((f) => /-api\.ts$|auth\.service\.ts$/.test(f));
    expect(apiClients.length).toBeGreaterThanOrEqual(3);

    for (const file of apiClients) {
      expect(code(file), path.relative(root, file)).toContain('API_BASE_URL');
    }
  });
});
