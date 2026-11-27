import { ChangeDetectionStrategy, Component, inject, input, signal } from '@angular/core';
import { AbstractControl, FormBuilder, ReactiveFormsModule, ValidationErrors, Validators } from '@angular/forms';
import { Router, RouterLink } from '@angular/router';
import { AuthService } from '../../core/auth/auth.service';
import { safeReturnUrl } from '../../core/auth/return-url';
import { NotificationService } from '../../core/notifications/notification.service';
import { messageFromError } from '../../core/problem-details';

/** Mirrors the server's rule (Identity enforces it regardless); checked here so the user finds out before submitting. */
export const MIN_PASSWORD_LENGTH = 12;

function passwordsMatch(group: AbstractControl): ValidationErrors | null {
  const password = group.get('password')?.value;
  const confirm = group.get('confirmPassword')?.value;
  return password && confirm && password !== confirm ? { passwordMismatch: true } : null;
}

@Component({
  selector: 'app-register-page',
  imports: [ReactiveFormsModule, RouterLink],
  templateUrl: './register-page.html',
  styleUrl: './register-page.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RegisterPage {
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly notifications = inject(NotificationService);

  /** Where to go once the account exists and the user is signed in (bound from the `returnUrl` query parameter). */
  readonly returnUrl = input<string | undefined>();

  protected readonly minPasswordLength = MIN_PASSWORD_LENGTH;

  protected readonly form = inject(FormBuilder).nonNullable.group(
    {
      email: ['', [Validators.required, Validators.email]],
      password: ['', [Validators.required, Validators.minLength(MIN_PASSWORD_LENGTH)]],
      confirmPassword: ['', [Validators.required]],
    },
    { validators: passwordsMatch },
  );

  protected readonly pending = signal(false);
  protected readonly serverError = signal<string | null>(null);

  protected submit(): void {
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      return;
    }

    this.pending.set(true);
    this.serverError.set(null);

    const { email, password } = this.form.getRawValue();
    this.auth.register(email, password).subscribe({
      next: () => this.signInAfterRegistering(email, password),
      error: (error: unknown) => {
        this.pending.set(false);
        this.serverError.set(messageFromError(error, 'Could not create the account. Please try again.'));
      },
    });
  }

  /**
   * Registering and signing in are two calls; doing them back to back means a new user lands signed in, in the
   * app, rather than being bounced to a sign-in form for credentials they typed seconds ago.
   *
   * If the sign-in fails AFTER the account was created (rate limit, a blip), staying on this page would strand the
   * user: pressing the button again would only say the email is taken. So they are sent to the sign-in page, with a
   * message saying what happened - the account exists, they just need to sign in.
   */
  private signInAfterRegistering(email: string, password: string): void {
    this.auth.login(email, password).subscribe({
      next: () => void this.router.navigateByUrl(safeReturnUrl(this.returnUrl())),
      error: (error: unknown) => {
        this.notifications.info(`Your account was created, but signing in failed: ${messageFromError(error, 'please try again.')} Please sign in.`);
        void this.router.navigate(['/login'], { queryParams: this.returnUrl() ? { returnUrl: this.returnUrl() } : undefined });
      },
    });
  }

  protected get passwordMismatch(): boolean {
    return this.form.hasError('passwordMismatch') && this.form.controls.confirmPassword.touched;
  }
}
