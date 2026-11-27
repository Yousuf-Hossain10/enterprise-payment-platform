import { TestBed } from '@angular/core/testing';
import { Title } from '@angular/platform-browser';
import { Router, TitleStrategy, provideRouter } from '@angular/router';

import { routes } from '../app.routes';
import { provideAuthStub } from '../testing/auth-testing';
import { API_BASE_URL } from './api-config';
import { AppTitleStrategy } from './app-title-strategy';

describe('AppTitleStrategy', () => {
  // Signed in, so the guarded wallet and payments routes resolve to their own pages (and titles).
  beforeEach(() =>
    TestBed.configureTestingModule({
      providers: [provideRouter(routes), { provide: TitleStrategy, useClass: AppTitleStrategy }, provideAuthStub(true).provider],
    }),
  );

  it.each([
    ['/login', 'Sign in - Payment Platform'],
    ['/register', 'Create an account - Payment Platform'],
    ['/wallet', 'Wallet - Payment Platform'],
    ['/payments', 'Payments - Payment Platform'],
    ['/missing', 'Page not found - Payment Platform'],
  ])('sets the document title for %s to "%s"', async (url, expected) => {
    await TestBed.inject(Router).navigateByUrl(url);

    expect(TestBed.inject(Title).getTitle()).toBe(expected);
  });

  it('falls back to the bare app name for a route that declares no title', async () => {
    TestBed.inject(Router).resetConfig([{ path: 'untitled', children: [] }]);
    await TestBed.inject(Router).navigateByUrl('/untitled');

    expect(TestBed.inject(Title).getTitle()).toBe('Payment Platform');
  });
});

describe('API_BASE_URL', () => {
  it('is relative, so the frontend only ever addresses its own origin (the gateway)', () => {
    const base = TestBed.inject(API_BASE_URL);

    expect(base.startsWith('/')).toBe(true);
    expect(base).not.toMatch(/^[a-z]+:\/\//i);
  });
});
