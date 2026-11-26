import { InjectionToken } from '@angular/core';

/**
 * Base path for every backend call. Relative on purpose: the frontend only ever talks to the Gateway,
 * on its own origin - in development the dev server proxies /api to the gateway (proxy.conf.json), in
 * the packaged stack the gateway is reached at the same origin - so there is no cross-origin traffic,
 * no CORS configuration, and no service address anywhere in the browser code.
 */
export const API_BASE_URL = new InjectionToken<string>('API_BASE_URL', {
  providedIn: 'root',
  factory: () => '/api/v1',
});
