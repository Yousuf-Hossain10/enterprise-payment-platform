import { HttpErrorResponse, HttpInterceptorFn, HttpRequest } from '@angular/common/http';
import { inject } from '@angular/core';
import { catchError, switchMap, throwError } from 'rxjs';

import { API_BASE_URL } from '../api-config';
import { AuthService } from './auth.service';

/**
 * Attaches the access token to calls to OUR API and, when the server answers 401, silently refreshes
 * and retries the request once - so an access token expiring mid-session is invisible to the user.
 *
 * - The token goes only to requests under API_BASE_URL. Anything else (a CDN, a third-party script's
 *   own calls) never sees it.
 * - /auth/* calls (login, register, refresh, logout) are left alone: they either need no token or are
 *   the refresh itself, and refreshing in response to a failed refresh would loop.
 * - Exactly one retry. If the retried request is still 401 the session is genuinely gone, so the user
 *   is sent to sign in rather than the request being retried forever.
 * - Concurrent 401s share one refresh (AuthService.refresh is single-flight), because refresh tokens
 *   rotate on use and a second parallel refresh would be rejected and sign the user out.
 */
export const authInterceptor: HttpInterceptorFn = (request, next) => {
  const auth = inject(AuthService);
  const baseUrl = inject(API_BASE_URL);

  if (!isApiRequest(request.url, baseUrl) || isAuthCall(request.url, baseUrl)) {
    return next(request);
  }

  const send = (token: string | null) => next(withBearer(request, token));

  return send(auth.accessToken()).pipe(
    catchError((error: unknown) => {
      if (!(error instanceof HttpErrorResponse) || error.status !== 401) {
        return throwError(() => error);
      }

      return auth.refresh().pipe(
        catchError((refreshError: unknown) => {
          // The server rejected the refresh token (session over) - or there was none. A refresh that
          // failed for a transient reason (network, 502) keeps the session; the original error surfaces.
          if (!auth.isAuthenticated()) {
            auth.handleSessionLost();
          }
          return throwError(() => refreshError);
        }),
        switchMap((token) =>
          send(token).pipe(
            catchError((retryError: unknown) => {
              if (retryError instanceof HttpErrorResponse && retryError.status === 401) {
                auth.handleSessionLost();
              }
              return throwError(() => retryError);
            }),
          ),
        ),
      );
    }),
  );
};

function withBearer(request: HttpRequest<unknown>, token: string | null): HttpRequest<unknown> {
  return token ? request.clone({ setHeaders: { Authorization: `Bearer ${token}` } }) : request;
}

function isApiRequest(url: string, baseUrl: string): boolean {
  return url === baseUrl || url.startsWith(`${baseUrl}/`);
}

function isAuthCall(url: string, baseUrl: string): boolean {
  return url.startsWith(`${baseUrl}/auth/`);
}
