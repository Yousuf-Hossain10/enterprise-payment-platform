import { HttpErrorResponse, provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { vi } from 'vitest';

import { fakeJwt, tokenResponse } from '../../testing/auth-testing';
import { AuthService, NoSessionError } from './auth.service';
import { TokenStorage } from './token-storage';

describe('AuthService', () => {
  let http: HttpTestingController;
  let auth: AuthService;
  let storage: TokenStorage;

  beforeEach(() => {
    sessionStorage.clear();
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: '**', children: [] }]),
        provideHttpClient(),
        provideHttpClientTesting(),
      ],
    });
    http = TestBed.inject(HttpTestingController);
    auth = TestBed.inject(AuthService);
    storage = TestBed.inject(TokenStorage);
  });

  afterEach(() => http.verify());

  describe('register', () => {
    it('posts the new account details and does not sign in by itself', async () => {
      const done = firstValueFrom(auth.register('ada@example.com', 'a-long-enough-password'));

      const request = http.expectOne('/api/v1/auth/register');
      expect(request.request.method).toBe('POST');
      expect(request.request.body).toEqual({ email: 'ada@example.com', password: 'a-long-enough-password' });
      request.flush({ id: 'u1' }, { status: 201, statusText: 'Created' });
      await done;

      expect(auth.isAuthenticated()).toBe(false);
      expect(storage.read()).toBeNull();
    });

    it('surfaces a refusal (email already registered) to the caller', async () => {
      const done = firstValueFrom(auth.register('ada@example.com', 'pw')).catch((e: unknown) => e);

      http.expectOne('/api/v1/auth/register').flush({ title: 'Registration failed' }, { status: 409, statusText: 'Conflict' });

      expect(await done).toBeInstanceOf(HttpErrorResponse);
    });
  });

  describe('login', () => {
    it('signs in: holds the access token in memory and persists only the refresh token', async () => {
      const access = fakeJwt({ email: 'ada@example.com' });
      const done = firstValueFrom(auth.login('ada@example.com', 'a-long-password'));

      const request = http.expectOne('/api/v1/auth/login');
      expect(request.request.method).toBe('POST');
      expect(request.request.body).toEqual({ email: 'ada@example.com', password: 'a-long-password' });
      request.flush(tokenResponse(access, 'refresh-1'));
      await done;

      expect(auth.isAuthenticated()).toBe(true);
      expect(auth.accessToken()).toBe(access);
      expect(auth.email()).toBe('ada@example.com');
      expect(storage.read()).toBe('refresh-1');
      // The access token must never be written to storage.
      expect(JSON.stringify({ ...sessionStorage })).not.toContain(access);
      expect(JSON.stringify({ ...localStorage })).not.toContain(access);
    });

    it('stays signed out and stores nothing when the credentials are rejected', async () => {
      const done = firstValueFrom(auth.login('ada@example.com', 'wrong')).catch((e: unknown) => e);

      http.expectOne('/api/v1/auth/login').flush({ title: 'Login failed' }, { status: 401, statusText: 'Unauthorized' });
      const error = await done;

      expect(error).toBeInstanceOf(HttpErrorResponse);
      expect(auth.isAuthenticated()).toBe(false);
      expect(storage.read()).toBeNull();
    });
  });

  describe('refresh', () => {
    beforeEach(async () => {
      storage.write('refresh-1');
    });

    it('rotates: presents the stored refresh token and stores the replacement', async () => {
      const done = firstValueFrom(auth.refresh());

      const request = http.expectOne('/api/v1/auth/refresh');
      expect(request.request.body).toEqual({ refreshToken: 'refresh-1' });
      request.flush(tokenResponse('access-2', 'refresh-2'));

      expect(await done).toBe('access-2');
      expect(auth.accessToken()).toBe('access-2');
      expect(storage.read()).toBe('refresh-2');
    });

    it('is single-flight: concurrent callers share ONE request, because the token rotates on use', async () => {
      const first = firstValueFrom(auth.refresh());
      const second = firstValueFrom(auth.refresh());
      const third = firstValueFrom(auth.refresh());

      // If these were three requests, the 2nd and 3rd would present an already-rotated token and be rejected.
      http.expectOne('/api/v1/auth/refresh').flush(tokenResponse('access-2', 'refresh-2'));

      expect(await Promise.all([first, second, third])).toEqual(['access-2', 'access-2', 'access-2']);
    });

    it('starts a fresh request for a later refresh once the first has finished', async () => {
      const first = firstValueFrom(auth.refresh());
      http.expectOne('/api/v1/auth/refresh').flush(tokenResponse('access-2', 'refresh-2'));
      await first;

      const second = firstValueFrom(auth.refresh());
      const request = http.expectOne('/api/v1/auth/refresh');
      expect(request.request.body).toEqual({ refreshToken: 'refresh-2' });
      request.flush(tokenResponse('access-3', 'refresh-3'));

      expect(await second).toBe('access-3');
    });

    it('ends the session when the server rejects the refresh token', async () => {
      const done = firstValueFrom(auth.refresh()).catch((e: unknown) => e);

      http.expectOne('/api/v1/auth/refresh').flush({ title: 'Refresh failed' }, { status: 401, statusText: 'Unauthorized' });
      await done;

      expect(auth.isAuthenticated()).toBe(false);
      expect(storage.read()).toBeNull();
    });

    it('keeps the session when the failure says nothing about the token (network down)', async () => {
      const done = firstValueFrom(auth.refresh()).catch((e: unknown) => e);

      http.expectOne('/api/v1/auth/refresh').error(new ProgressEvent('error'), { status: 0 });
      await done;

      // The token may be perfectly good; clearing it would sign the user out over a blip.
      expect(storage.read()).toBe('refresh-1');
    });

    it('keeps the session on a gateway 502', async () => {
      const done = firstValueFrom(auth.refresh()).catch((e: unknown) => e);

      http.expectOne('/api/v1/auth/refresh').flush('', { status: 502, statusText: 'Bad Gateway' });
      await done;

      expect(storage.read()).toBe('refresh-1');
    });

    it('fails with NoSessionError, without a request, when there is no refresh token', async () => {
      storage.clear();

      await expect(firstValueFrom(auth.refresh())).rejects.toBeInstanceOf(NoSessionError);
      http.expectNone('/api/v1/auth/refresh');
    });
  });

  describe('restoreSession', () => {
    it('re-establishes a session after a reload from the stored refresh token', async () => {
      storage.write('refresh-1');
      const restored = auth.restoreSession();

      http.expectOne('/api/v1/auth/refresh').flush(tokenResponse(fakeJwt({ email: 'ada@example.com' }), 'refresh-2'));
      await restored;

      expect(auth.isAuthenticated()).toBe(true);
      expect(auth.email()).toBe('ada@example.com');
    });

    it('does nothing, and makes no request, when nobody was signed in', async () => {
      await auth.restoreSession();

      http.expectNone('/api/v1/auth/refresh');
      expect(auth.isAuthenticated()).toBe(false);
    });

    it('never rejects: a rejected refresh token just leaves the user signed out', async () => {
      storage.write('stale');
      const restored = auth.restoreSession();

      http.expectOne('/api/v1/auth/refresh').flush({}, { status: 401, statusText: 'Unauthorized' });

      await expect(restored).resolves.toBeUndefined();
      expect(auth.isAuthenticated()).toBe(false);
      expect(storage.read()).toBeNull();
    });
  });

  describe('logout', () => {
    async function signIn() {
      const done = firstValueFrom(auth.login('ada@example.com', 'pw'));
      http.expectOne('/api/v1/auth/login').flush(tokenResponse(fakeJwt({ email: 'ada@example.com' }), 'refresh-1'));
      await done;
    }

    it('clears the session immediately and revokes the refresh token on the server', async () => {
      await signIn();

      const done = firstValueFrom(auth.logout());

      // Signed out locally before the server has even answered.
      expect(auth.isAuthenticated()).toBe(false);
      expect(storage.read()).toBeNull();
      const request = http.expectOne('/api/v1/auth/logout');
      expect(request.request.body).toEqual({ refreshToken: 'refresh-1' });
      request.flush(null, { status: 204, statusText: 'No Content' });
      await done;
    });

    it('still signs the user out when the server cannot be reached', async () => {
      await signIn();

      const done = firstValueFrom(auth.logout(), { defaultValue: undefined });
      http.expectOne('/api/v1/auth/logout').error(new ProgressEvent('error'), { status: 0 });
      await done;

      expect(auth.isAuthenticated()).toBe(false);
    });

    it('sends the user to the sign-in page', async () => {
      await signIn();
      const navigate = vi.spyOn(TestBed.inject(Router), 'navigate');

      auth.logout().subscribe();
      http.expectOne('/api/v1/auth/logout').flush(null, { status: 204, statusText: 'No Content' });

      expect(navigate).toHaveBeenCalledWith(['/login']);
    });

    it('makes no server call when there was no session', async () => {
      await firstValueFrom(auth.logout());

      http.expectNone('/api/v1/auth/logout');
    });
  });

  describe('handleSessionLost', () => {
    it('clears the session and sends the user to sign in, remembering where they were', async () => {
      await TestBed.inject(Router).navigateByUrl('/payments');
      storage.write('refresh-1');
      const navigate = vi.spyOn(TestBed.inject(Router), 'navigate');

      auth.handleSessionLost();

      expect(auth.isAuthenticated()).toBe(false);
      expect(storage.read()).toBeNull();
      expect(navigate).toHaveBeenCalledWith(['/login'], { queryParams: { returnUrl: '/payments' } });
    });

    it('does not redirect again when the user is already on the sign-in page', async () => {
      await TestBed.inject(Router).navigateByUrl('/login');
      const navigate = vi.spyOn(TestBed.inject(Router), 'navigate');

      auth.handleSessionLost();

      expect(navigate).not.toHaveBeenCalled();
    });
  });

  describe('email', () => {
    it('is null for a token it cannot read rather than throwing', async () => {
      const done = firstValueFrom(auth.login('a@b.c', 'pw'));
      http.expectOne('/api/v1/auth/login').flush(tokenResponse('not-a-jwt', 'r'));
      await done;

      expect(auth.isAuthenticated()).toBe(true);
      expect(auth.email()).toBeNull();
    });
  });
});

describe('TokenStorage', () => {
  it('degrades quietly when storage is unavailable', () => {
    const storage = TestBed.inject(TokenStorage);
    const blocked = vi.spyOn(Storage.prototype, 'getItem').mockImplementation(() => {
      throw new DOMException('blocked', 'SecurityError');
    });
    const blockedSet = vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new DOMException('blocked', 'QuotaExceededError');
    });

    expect(storage.read()).toBeNull();
    expect(() => storage.write('x')).not.toThrow();

    blocked.mockRestore();
    blockedSet.mockRestore();
  });
});
