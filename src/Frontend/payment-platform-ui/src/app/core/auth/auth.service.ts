import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import {
  EMPTY,
  Observable,
  catchError,
  finalize,
  firstValueFrom,
  map,
  of,
  shareReplay,
  tap,
  throwError,
} from 'rxjs';

import { API_BASE_URL } from '../api-config';
import { TokenStorage } from './token-storage';

interface TokenResponse {
  accessToken: string;
  accessTokenExpiresAtUtc: string;
  refreshToken: string;
  refreshTokenExpiresAtUtc: string;
}

/** Thrown by {@link AuthService.refresh} when there is no refresh token to present at all. */
export class NoSessionError extends Error {
  constructor() {
    super('There is no session to refresh.');
  }
}

@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly http = inject(HttpClient);
  private readonly baseUrl = inject(API_BASE_URL);
  private readonly storage = inject(TokenStorage);
  private readonly router = inject(Router);

  private readonly accessTokenState = signal<string | null>(null);

  /** The current access token, or null when signed out. Held in memory only - see TokenStorage. */
  readonly accessToken = this.accessTokenState.asReadonly();
  readonly isAuthenticated = computed(() => this.accessTokenState() !== null);
  /** The signed-in user's email, read from the token's claims for display; null when signed out. */
  readonly email = computed(() => emailFromToken(this.accessTokenState()));

  private inFlightRefresh: Observable<string> | null = null;

  /** Creates an account. Does not sign in - the caller decides (the register page signs in straight after). */
  register(email: string, password: string): Observable<void> {
    return this.http.post<unknown>(`${this.baseUrl}/auth/register`, { email, password }).pipe(map(() => undefined));
  }

  login(email: string, password: string): Observable<void> {
    return this.http
      .post<TokenResponse>(`${this.baseUrl}/auth/login`, { email, password })
      .pipe(
        tap((tokens) => this.accept(tokens)),
        map(() => undefined),
      );
  }

  /**
   * Exchanges the stored refresh token for a new access token.
   *
   * SINGLE-FLIGHT: while one refresh is in progress every caller shares it. This is not an optimisation,
   * it is required for correctness - Identity rotates refresh tokens on use (the presented token is
   * revoked and replaced), so two parallel refreshes would present the same token, the second would be
   * rejected, and the user would be signed out for nothing. A page that fires several requests as an
   * access token expires would otherwise trigger exactly that.
   *
   * A refresh the server REJECTS (401/400: the token is expired, revoked or already used) ends the
   * session. A failure that says nothing about the token (network down, gateway 502) does not - the
   * session is kept so a retry can succeed.
   */
  refresh(): Observable<string> {
    if (this.inFlightRefresh) {
      return this.inFlightRefresh;
    }

    const refreshToken = this.storage.read();
    if (!refreshToken) {
      return throwError(() => new NoSessionError());
    }

    const shared = this.http
      .post<TokenResponse>(`${this.baseUrl}/auth/refresh`, { refreshToken })
      .pipe(
        tap((tokens) => this.accept(tokens)),
        map((tokens) => tokens.accessToken),
        catchError((error: unknown) => {
          if (error instanceof HttpErrorResponse && (error.status === 401 || error.status === 400)) {
            this.clearSession();
          }
          return throwError(() => error);
        }),
        finalize(() => (this.inFlightRefresh = null)),
        shareReplay({ bufferSize: 1, refCount: false }),
      );

    this.inFlightRefresh = shared;
    // Subscribe now: the shared request must start (and later clear inFlightRefresh) even if the first
    // caller never subscribes. Errors still reach every real subscriber; this one only keeps it hot.
    shared.subscribe({ error: () => undefined });
    return shared;
  }

  /**
   * Re-establishes a session after a page reload from the stored refresh token. Never rejects and never
   * blocks start-up on failure: if the token is gone or rejected the user simply lands signed out.
   */
  async restoreSession(): Promise<void> {
    if (!this.storage.read()) {
      return;
    }
    await firstValueFrom(this.refresh().pipe(catchError(() => of(null))));
  }

  /**
   * Signs out: the local session is cleared first (the UI responds immediately and the user is signed
   * out even if the server is unreachable), then the refresh token is revoked server-side best-effort.
   */
  logout(): Observable<void> {
    const refreshToken = this.storage.read();
    this.clearSession();
    void this.router.navigate(['/login']);

    if (!refreshToken) {
      return of(undefined);
    }
    return this.http.post<void>(`${this.baseUrl}/auth/logout`, { refreshToken }).pipe(
      map(() => undefined),
      catchError(() => EMPTY),
    );
  }

  /** The session is gone and cannot be recovered (refresh rejected, or a retried request still 401s). */
  handleSessionLost(): void {
    this.clearSession();
    if (!this.router.url.startsWith('/login')) {
      void this.router.navigate(['/login'], { queryParams: { returnUrl: this.router.url } });
    }
  }

  private accept(tokens: TokenResponse): void {
    this.accessTokenState.set(tokens.accessToken);
    this.storage.write(tokens.refreshToken);
  }

  private clearSession(): void {
    this.accessTokenState.set(null);
    this.storage.clear();
  }
}

/** Reads the `email` claim from a JWT payload for display. The signature is NOT checked - only the server's validation counts. */
function emailFromToken(token: string | null): string | null {
  if (!token) {
    return null;
  }
  try {
    const payload = token.split('.')[1];
    const json = atob(payload.replace(/-/g, '+').replace(/_/g, '/'));
    const claims = JSON.parse(json) as { email?: unknown };
    return typeof claims.email === 'string' ? claims.email : null;
  } catch {
    return null;
  }
}
