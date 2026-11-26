import { signal } from '@angular/core';
import { Observable, of } from 'rxjs';
import { vi } from 'vitest';

import { AuthService } from '../core/auth/auth.service';

/** Builds an (unsigned) JWT whose payload carries the given claims - enough for code that only reads claims. */
export function fakeJwt(claims: Record<string, unknown> = {}): string {
  const encode = (value: unknown) =>
    btoa(JSON.stringify(value)).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
  return `${encode({ alg: 'HS256', typ: 'JWT' })}.${encode(claims)}.signature`;
}

/** A server TokenResponse body. */
export function tokenResponse(accessToken: string, refreshToken: string) {
  const in15Minutes = new Date(Date.now() + 15 * 60_000).toISOString();
  const in14Days = new Date(Date.now() + 14 * 24 * 60 * 60_000).toISOString();
  return {
    accessToken,
    accessTokenExpiresAtUtc: in15Minutes,
    refreshToken,
    refreshTokenExpiresAtUtc: in14Days,
  };
}

/** A stand-in AuthService for tests of pages and routes that only care whether someone is signed in. */
export function authStub(signedIn: boolean, email = 'user@example.com') {
  const authenticated = signal(signedIn);
  return {
    isAuthenticated: authenticated.asReadonly(),
    email: signal(signedIn ? email : null).asReadonly(),
    accessToken: signal(signedIn ? 'token' : null).asReadonly(),
    login: vi.fn<(email: string, password: string) => Observable<void>>(() => of(undefined)),
    logout: vi.fn<() => Observable<void>>(() => of(undefined)),
    handleSessionLost: vi.fn(),
    setSignedIn: (value: boolean) => authenticated.set(value),
  };
}

export function provideAuthStub(signedIn: boolean) {
  const stub = authStub(signedIn);
  return { stub, provider: { provide: AuthService, useValue: stub } };
}
