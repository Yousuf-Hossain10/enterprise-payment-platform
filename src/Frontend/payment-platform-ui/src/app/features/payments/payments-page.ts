import { ChangeDetectionStrategy, Component } from '@angular/core';

// Scaffold: the page shell for the payments feature. The payment form is built on Day 50.
@Component({
  selector: 'app-payments-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<h1>Payments</h1>`,
})
export class PaymentsPage {}
