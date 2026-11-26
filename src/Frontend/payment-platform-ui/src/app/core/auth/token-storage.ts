import { Injectable } from '@angular/core';

const REFRESH_TOKEN_KEY = 'pp.refreshToken';

/**
 * Where the refresh token lives between page loads. The ACCESS token is deliberately never stored:
 * it is short-lived (15 minutes) and held in memory only, so script injected into the page cannot
 * read it from storage later. The refresh token must outlive a reload - otherwise every refresh of
 * the tab signs the user out - so it goes in sessionStorage: cleared when the tab closes, not shared
 * across tabs, and (unlike localStorage) not left on disk after the browser quits.
 *
 * This is a trade-off, not a free lunch: any script running in the page (XSS) can read
 * sessionStorage. The mitigations are that refresh tokens rotate on every use and are revocable
 * server-side (Security-Model.md section 2), and that the stronger alternative - an httpOnly session
 * cookie held by the gateway (the BFF pattern) - is recorded there as the production-grade next step.
 *
 * Storage can throw (private browsing modes, blocked site data), so every access is guarded and the
 * app degrades to "signed in for this page load only" rather than failing.
 */
@Injectable({ providedIn: 'root' })
export class TokenStorage {
  read(): string | null {
    try {
      return sessionStorage.getItem(REFRESH_TOKEN_KEY);
    } catch {
      return null;
    }
  }

  write(refreshToken: string): void {
    try {
      sessionStorage.setItem(REFRESH_TOKEN_KEY, refreshToken);
    } catch {
      // Storage unavailable: the session simply will not survive a reload.
    }
  }

  clear(): void {
    try {
      sessionStorage.removeItem(REFRESH_TOKEN_KEY);
    } catch {
      // Nothing to clear if storage is unavailable.
    }
  }
}
