import { ChangeDetectionStrategy, Component } from '@angular/core';

// Scaffold: the page shell for the wallet feature. The balance view is built on Day 50.
@Component({
  selector: 'app-wallet-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<h1>Wallet</h1>`,
})
export class WalletPage {}
