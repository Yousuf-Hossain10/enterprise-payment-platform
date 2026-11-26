import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';

import { AuthService } from './auth.service';

/**
 * Keeps signed-out users off pages that need a session, sending them to sign in and remembering
 * where they were going so they land there afterwards. This is a convenience, not a security
 * boundary: anything the browser holds can be tampered with, so the real enforcement is the
 * gateway and services rejecting requests without a valid token.
 */
export const authGuard: CanActivateFn = (_route, state) => {
  if (inject(AuthService).isAuthenticated()) {
    return true;
  }
  return inject(Router).createUrlTree(['/login'], { queryParams: { returnUrl: state.url } });
};
