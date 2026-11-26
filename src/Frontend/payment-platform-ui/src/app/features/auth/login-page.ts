import { ChangeDetectionStrategy, Component, OnInit, inject, input, signal } from '@angular/core';
import { FormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { Router } from '@angular/router';

import { AuthService } from '../../core/auth/auth.service';
import { messageFromError } from '../../core/problem-details';

@Component({
  selector: 'app-login-page',
  imports: [ReactiveFormsModule],
  templateUrl: './login-page.html',
  styleUrl: './login-page.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class LoginPage implements OnInit {
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);

  /** Where to go after signing in. Bound from the `returnUrl` query parameter (withComponentInputBinding). */
  readonly returnUrl = input<string | undefined>();

  protected readonly form = inject(FormBuilder).nonNullable.group({
    email: ['', [Validators.required, Validators.email]],
    password: ['', [Validators.required]],
  });

  protected readonly pending = signal(false);
  protected readonly serverError = signal<string | null>(null);

  ngOnInit(): void {
    // Someone who is already signed in has no use for the form. Done in ngOnInit, not the constructor:
    // component inputs (returnUrl) are not bound yet while the constructor runs.
    if (this.auth.isAuthenticated()) {
      void this.router.navigateByUrl(this.destination());
    }
  }

  protected submit(): void {
    if (this.form.invalid) {
      // Reveal every field's error at once and let the user fix them, rather than a silent no-op.
      this.form.markAllAsTouched();
      return;
    }

    this.pending.set(true);
    this.serverError.set(null);

    const { email, password } = this.form.getRawValue();
    this.auth.login(email, password).subscribe({
      next: () => void this.router.navigateByUrl(this.destination()),
      error: (error: unknown) => {
        this.pending.set(false);
        this.serverError.set(messageFromError(error, 'Sign-in failed. Please try again.'));
      },
    });
  }

  /**
   * The post-login destination, restricted to a path within this app. A `returnUrl` of `https://evil.example`
   * or `//evil.example` would turn the sign-in page into an open redirect (a phishing aid), so anything that
   * is not a same-origin absolute path falls back to the wallet.
   */
  private destination(): string {
    const target = this.returnUrl();
    const isLocalPath = !!target && target.startsWith('/') && !target.startsWith('//') && !target.includes('\\');
    return isLocalPath ? target : '/wallet';
  }
}
