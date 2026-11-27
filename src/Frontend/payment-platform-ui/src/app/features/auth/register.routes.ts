import { Routes } from '@angular/router';

export const REGISTER_ROUTES: Routes = [
  { path: '', title: 'Create an account', loadComponent: () => import('./register-page').then((m) => m.RegisterPage) },
];
