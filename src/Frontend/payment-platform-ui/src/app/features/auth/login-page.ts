import { ChangeDetectionStrategy, Component } from '@angular/core';

// Scaffold: the page shell for the auth feature. The sign-in form, session handling and silent
// token refresh are built on Day 49.
@Component({
  selector: 'app-login-page',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<h1>Sign in</h1>`,
})
export class LoginPage {}
