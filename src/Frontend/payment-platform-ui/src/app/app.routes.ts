import { Routes } from '@angular/router';

import { authGuard } from './core/auth/auth.guard';

/**
 * Top-level routes. Each feature is a lazy-loaded route tree (its own bundle, loaded on first visit),
 * not an NgModule - standalone components make the module layer unnecessary. Features live under
 * features/<name>/ and own their pages, services and routes; app-wide plumbing lives in core/ and
 * reusable presentation in shared/ (see the project README).
 *
 * Wallet and payments need a session (authGuard); sign-in obviously does not. The guard is a
 * convenience - the gateway and services enforce authentication for real.
 */
export const routes: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'wallet' },
  { path: 'login', loadChildren: () => import('./features/auth/auth.routes').then((m) => m.AUTH_ROUTES) },
  {
    path: 'register',
    loadChildren: () => import('./features/auth/register.routes').then((m) => m.REGISTER_ROUTES),
  },
  {
    path: 'wallet',
    canActivate: [authGuard],
    loadChildren: () => import('./features/wallet/wallet.routes').then((m) => m.WALLET_ROUTES),
  },
  {
    path: 'payments',
    canActivate: [authGuard],
    loadChildren: () => import('./features/payments/payments.routes').then((m) => m.PAYMENTS_ROUTES),
  },
  {
    path: '**',
    title: 'Page not found',
    loadComponent: () => import('./core/not-found-page').then((m) => m.NotFoundPage),
  },
];
