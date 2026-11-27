import { DEFAULT_DESTINATION, safeReturnUrl } from './return-url';

describe('safeReturnUrl', () => {
  it.each(['/wallet', '/payments', '/payments?tab=2', '/wallet#top', '/a/b/c'])('keeps the in-app path %s', (path) => {
    expect(safeReturnUrl(path)).toBe(path);
  });

  it.each([
    'https://evil.example/phish',
    'http://evil.example',
    '//evil.example',
    '/\\evil.example',
    '\\\\evil.example',
    'javascript:alert(1)',
    'payments',
    '',
    '/wallet\nSet-Cookie: x=y',
    '/wallet\u0000',
  ])('refuses %j and falls back to the default', (target) => {
    expect(safeReturnUrl(target)).toBe(DEFAULT_DESTINATION);
  });

  it('falls back for a missing value', () => {
    expect(safeReturnUrl(undefined)).toBe(DEFAULT_DESTINATION);
    expect(safeReturnUrl(null)).toBe(DEFAULT_DESTINATION);
  });
});
