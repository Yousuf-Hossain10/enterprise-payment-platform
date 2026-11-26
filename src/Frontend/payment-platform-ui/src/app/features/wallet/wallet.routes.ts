import { Routes } from '@angular/router';

export const WALLET_ROUTES: Routes = [
  { path: '', title: 'Wallet', loadComponent: () => import('./wallet-page').then((m) => m.WalletPage) },
];
