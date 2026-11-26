import { Routes } from '@angular/router';

export const AUTH_ROUTES: Routes = [
  { path: '', title: 'Sign in', loadComponent: () => import('./login-page').then((m) => m.LoginPage) },
];
