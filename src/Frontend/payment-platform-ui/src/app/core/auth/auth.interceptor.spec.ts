import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { vi } from 'vitest';

import { fakeJwt, tokenResponse } from '../../testing/auth-testing';
import { authInterceptor } from './auth.interceptor';
import { AuthService } from './auth.service';
import { TokenStorage } from './token-storage';

describe('authInterceptor', () => {
  let http: HttpClient;
  let controller: HttpTestingController;
  let auth: AuthService;
  let storage: TokenStorage;
  let navigate: ReturnType<typeof vi.spyOn>;

  beforeEach(async () => {
    sessionStorage.clear();
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: '**', children: [] }]),
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
      ],
    });
    http = TestBed.inject(HttpClient);
    controller = TestBed.inject(HttpTestingController);
    auth = TestBed.inject(AuthService);
    storage = TestBed.inject(TokenStorage);
    navigate = vi.spyOn(TestBed.inject(Router), 'navigate');

    // Start signed in: access-1 in memory, refresh-1 stored.
    const login = firstValueFrom(auth.login('ada@example.com', 'pw'));
    controller.expectOne('/api/v1/auth/login').flush(tokenResponse('access-1', 'refresh-1'));
    await login;
  });

  afterEach(() => controller.verify());

  it('attaches the access token to calls to our API', () => {
    http.get('/api/v1/payments').subscribe();

    expect(controller.expectOne('/api/v1/payments').request.headers.get('Authorization')).toBe('Bearer access-1');
  });

  it('never sends the token to anything outside our API', () => {
    http.get('https://cdn.example.com/lib.js').subscribe();
    http.get('/assets/logo.svg').subscribe();

    expect(controller.expectOne('https://cdn.example.com/lib.js').request.headers.has('Authorization')).toBe(false);
    expect(controller.expectOne('/assets/logo.svg').request.headers.has('Authorization')).toBe(false);
  });

  it('does not touch the auth endpoints themselves', () => {
    http.post('/api/v1/auth/login', {}).subscribe({ error: () => undefined });

    const request = controller.expectOne('/api/v1/auth/login');
    expect(request.request.headers.has('Authorization')).toBe(false);
    request.flush({}, { status: 401, statusText: 'Unauthorized' });
    // A failed login must not trigger a refresh.
    controller.expectNone('/api/v1/auth/refresh');
  });

  it('passes a successful response straight through', async () => {
    const done = firstValueFrom(http.get<{ ok: boolean }>('/api/v1/payments'));

    controller.expectOne('/api/v1/payments').flush({ ok: true });

    expect(await done).toEqual({ ok: true });
  });

  describe('when the access token has expired (401)', () => {
    it('silently refreshes and retries once with the new token - the caller never sees the 401', async () => {
      const done = firstValueFrom(http.get<{ ok: boolean }>('/api/v1/payments'));

      controller.expectOne('/api/v1/payments').flush({}, { status: 401, statusText: 'Unauthorized' });
      controller.expectOne('/api/v1/auth/refresh').flush(tokenResponse('access-2', 'refresh-2'));
      const retry = controller.expectOne('/api/v1/payments');
      expect(retry.request.headers.get('Authorization')).toBe('Bearer access-2');
      retry.flush({ ok: true });

      expect(await done).toEqual({ ok: true });
      expect(auth.isAuthenticated()).toBe(true);
      expect(storage.read()).toBe('refresh-2');
      expect(navigate).not.toHaveBeenCalled();
    });

    it('shares ONE refresh between concurrent 401s, then retries every request with the new token', async () => {
      const a = firstValueFrom(http.get('/api/v1/payments'));
      const b = firstValueFrom(http.get('/api/v1/wallet/accounts/1'));
      const c = firstValueFrom(http.get('/api/v1/audit'));

      controller.expectOne('/api/v1/payments').flush({}, { status: 401, statusText: 'Unauthorized' });
      controller.expectOne('/api/v1/wallet/accounts/1').flush({}, { status: 401, statusText: 'Unauthorized' });
      controller.expectOne('/api/v1/audit').flush({}, { status: 401, statusText: 'Unauthorized' });

      // Three expired calls, one refresh - Identity rotates tokens on use, so a second would be rejected
      // and sign the user out.
      controller.expectOne('/api/v1/auth/refresh').flush(tokenResponse('access-2', 'refresh-2'));

      for (const url of ['/api/v1/payments', '/api/v1/wallet/accounts/1', '/api/v1/audit']) {
        const retry = controller.expectOne(url);
        expect(retry.request.headers.get('Authorization')).toBe('Bearer access-2');
        retry.flush({});
      }
      await Promise.all([a, b, c]);
      expect(auth.isAuthenticated()).toBe(true);
    });

    it('does not retry forever: a request still 401 after a good refresh ends the session', async () => {
      const done = firstValueFrom(http.get('/api/v1/payments')).catch((e: unknown) => e);

      controller.expectOne('/api/v1/payments').flush({}, { status: 401, statusText: 'Unauthorized' });
      controller.expectOne('/api/v1/auth/refresh').flush(tokenResponse('access-2', 'refresh-2'));
      controller.expectOne('/api/v1/payments').flush({}, { status: 401, statusText: 'Unauthorized' });
      const error = await done;

      expect((error as { status: number }).status).toBe(401);
      controller.expectNone('/api/v1/auth/refresh'); // exactly one retry, no second refresh
      expect(auth.isAuthenticated()).toBe(false);
      expect(navigate).toHaveBeenCalledWith(['/login'], expect.anything());
    });

    it('signs the user out and sends them to sign in when the refresh token is rejected', async () => {
      const done = firstValueFrom(http.get('/api/v1/payments')).catch((e: unknown) => e);

      controller.expectOne('/api/v1/payments').flush({}, { status: 401, statusText: 'Unauthorized' });
      controller.expectOne('/api/v1/auth/refresh').flush({}, { status: 401, statusText: 'Unauthorized' });
      await done;

      expect(auth.isAuthenticated()).toBe(false);
      expect(storage.read()).toBeNull();
      expect(navigate).toHaveBeenCalledWith(['/login'], expect.anything());
    });

    it('keeps the user signed in when the refresh fails for a transient reason', async () => {
      const done = firstValueFrom(http.get('/api/v1/payments')).catch((e: unknown) => e);

      controller.expectOne('/api/v1/payments').flush({}, { status: 401, statusText: 'Unauthorized' });
      controller.expectOne('/api/v1/auth/refresh').flush('', { status: 502, statusText: 'Bad Gateway' });
      await done;

      // A gateway blip is not a reason to throw away a perfectly good session.
      expect(storage.read()).toBe('refresh-1');
      expect(navigate).not.toHaveBeenCalled();
    });
  });

  describe('other failures', () => {
    it.each([400, 403, 404, 409, 429, 500, 502])('passes a %i straight through with no refresh attempt', async (status) => {
      const done = firstValueFrom(http.get('/api/v1/payments')).catch((e: unknown) => e);

      controller.expectOne('/api/v1/payments').flush({}, { status, statusText: 'Error' });
      const error = await done;

      expect((error as { status: number }).status).toBe(status);
      controller.expectNone('/api/v1/auth/refresh');
      expect(auth.isAuthenticated()).toBe(true);
    });
  });

  it('uses the claims of whichever token is current', async () => {
    const done = firstValueFrom(http.get('/api/v1/payments'));
    controller.expectOne('/api/v1/payments').flush({}, { status: 401, statusText: 'Unauthorized' });
    controller.expectOne('/api/v1/auth/refresh').flush(tokenResponse(fakeJwt({ email: 'rotated@example.com' }), 'refresh-2'));
    controller.expectOne('/api/v1/payments').flush({});
    await done;

    expect(auth.email()).toBe('rotated@example.com');
  });
});
