import { HttpErrorResponse } from '@angular/common/http';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { Subject, of, throwError } from 'rxjs';
import { vi } from 'vitest';

import { AuthService } from '../../core/auth/auth.service';
import { authStub } from '../../testing/auth-testing';
import { LoginPage } from './login-page';

describe('LoginPage', () => {
  let stub: ReturnType<typeof authStub>;
  let navigateByUrl: ReturnType<typeof vi.spyOn>;

  async function render(options: { signedIn?: boolean; returnUrl?: string } = {}) {
    stub = authStub(options.signedIn ?? false);
    await TestBed.configureTestingModule({
      imports: [LoginPage],
      providers: [provideRouter([{ path: '**', children: [] }]), { provide: AuthService, useValue: stub }],
    }).compileComponents();
    navigateByUrl = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);

    const fixture = TestBed.createComponent(LoginPage);
    if (options.returnUrl !== undefined) {
      fixture.componentRef.setInput('returnUrl', options.returnUrl);
    }
    fixture.detectChanges();
    await fixture.whenStable();
    return fixture;
  }

  const el = (fixture: ComponentFixture<LoginPage>) => fixture.nativeElement as HTMLElement;
  const input = (fixture: ComponentFixture<LoginPage>, id: string) => el(fixture).querySelector<HTMLInputElement>(`#${id}`)!;

  function fill(fixture: ComponentFixture<LoginPage>, email: string, password: string) {
    for (const [id, value] of [['email', email], ['password', password]]) {
      const field = input(fixture, id);
      field.value = value;
      field.dispatchEvent(new Event('input'));
    }
  }

  async function submit(fixture: ComponentFixture<LoginPage>) {
    el(fixture).querySelector('form')!.dispatchEvent(new Event('submit'));
    fixture.detectChanges();
    await fixture.whenStable();
    fixture.detectChanges();
  }

  it('has a heading and labelled email and password fields with the right autocomplete hints', async () => {
    const fixture = await render();

    expect(el(fixture).querySelector('h1')?.textContent).toBe('Sign in');
    expect(el(fixture).querySelector('label[for="email"]')?.textContent).toBe('Email');
    expect(el(fixture).querySelector('label[for="password"]')?.textContent).toBe('Password');
    expect(input(fixture, 'email').getAttribute('autocomplete')).toBe('username');
    expect(input(fixture, 'password').getAttribute('autocomplete')).toBe('current-password');
    expect(input(fixture, 'password').type).toBe('password');
  });

  it('shows no errors before the user has interacted', async () => {
    const fixture = await render();

    expect(el(fixture).querySelector('.field-error')).toBeNull();
    expect(input(fixture, 'email').getAttribute('aria-invalid')).not.toBe('true');
  });

  it('does not call the server for an empty form; it reveals every error and ties each to its field', async () => {
    const fixture = await render();

    await submit(fixture);

    expect(stub.login).not.toHaveBeenCalled();
    expect(el(fixture).querySelector('#email-error')?.textContent).toContain('Enter your email address');
    expect(el(fixture).querySelector('#password-error')?.textContent).toContain('Enter your password');
    expect(input(fixture, 'email').getAttribute('aria-invalid')).toBe('true');
    expect(input(fixture, 'email').getAttribute('aria-describedby')).toBe('email-error');
    expect(input(fixture, 'password').getAttribute('aria-describedby')).toBe('password-error');
  });

  it('asks for a valid email address when the format is wrong', async () => {
    const fixture = await render();
    fill(fixture, 'not-an-email', 'pw');

    await submit(fixture);

    expect(stub.login).not.toHaveBeenCalled();
    expect(el(fixture).querySelector('#email-error')?.textContent).toContain('valid email address');
  });

  it('signs in with the entered credentials and goes to the wallet by default', async () => {
    const fixture = await render();
    fill(fixture, 'ada@example.com', 'a-long-password');

    await submit(fixture);

    expect(stub.login).toHaveBeenCalledWith('ada@example.com', 'a-long-password');
    expect(navigateByUrl).toHaveBeenCalledWith('/wallet');
  });

  it('returns the user to the page they were trying to reach', async () => {
    const fixture = await render({ returnUrl: '/payments' });
    fill(fixture, 'ada@example.com', 'pw');

    await submit(fixture);

    expect(navigateByUrl).toHaveBeenCalledWith('/payments');
  });

  it.each(['https://evil.example/phish', '//evil.example', '/\\evil.example', 'javascript:alert(1)', 'payments'])(
    'refuses to redirect to the off-site or malformed returnUrl %s (open-redirect protection)',
    async (returnUrl) => {
      const fixture = await render({ returnUrl });
      fill(fixture, 'ada@example.com', 'pw');

      await submit(fixture);

      expect(navigateByUrl).toHaveBeenCalledWith('/wallet');
    },
  );

  it('disables the button and announces progress while the request is in flight', async () => {
    const fixture = await render();
    const pending = new Subject<void>();
    stub.login.mockReturnValue(pending);
    fill(fixture, 'ada@example.com', 'pw');

    await submit(fixture);

    const button = el(fixture).querySelector<HTMLButtonElement>('button[type="submit"]')!;
    expect(button.disabled).toBe(true);
    expect(button.textContent).toContain('Signing in');
    expect(el(fixture).querySelector('form')!.getAttribute('aria-busy')).toBe('true');
  });

  it('shows the server\'s reason in an alert region and re-enables the form on a failed sign-in', async () => {
    const fixture = await render();
    stub.login.mockReturnValue(
      throwError(() => new HttpErrorResponse({ status: 401, error: { title: 'Login failed', detail: 'Invalid email or password.' } })),
    );
    fill(fixture, 'ada@example.com', 'wrong');

    await submit(fixture);

    const alert = el(fixture).querySelector('[role="alert"]')!;
    expect(alert.textContent).toContain('Invalid email or password.');
    expect(el(fixture).querySelector<HTMLButtonElement>('button[type="submit"]')!.disabled).toBe(false);
    expect(navigateByUrl).not.toHaveBeenCalled();
  });

  it('explains rate limiting rather than showing a blank failure', async () => {
    const fixture = await render();
    stub.login.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 429 })));
    fill(fixture, 'ada@example.com', 'pw');

    await submit(fixture);

    expect(el(fixture).querySelector('[role="alert"]')?.textContent).toMatch(/too many attempts/i);
  });

  it('keeps the alert region in the DOM when empty, so a screen reader announces the message when it appears', async () => {
    const fixture = await render();

    expect(el(fixture).querySelector('[role="alert"]')).not.toBeNull();
    expect(el(fixture).querySelector('[role="alert"]')?.textContent?.trim()).toBe('');
  });

  it('clears a previous error when the user tries again', async () => {
    const fixture = await render();
    stub.login.mockReturnValueOnce(throwError(() => new HttpErrorResponse({ status: 401, error: { detail: 'Invalid email or password.' } })));
    fill(fixture, 'ada@example.com', 'wrong');
    await submit(fixture);
    expect(el(fixture).querySelector('[role="alert"]')?.textContent).toContain('Invalid');

    stub.login.mockReturnValue(of(undefined));
    await submit(fixture);

    expect(el(fixture).querySelector('[role="alert"]')?.textContent?.trim()).toBe('');
  });

  it('sends someone who is already signed in straight on instead of showing the form', async () => {
    await render({ signedIn: true, returnUrl: '/payments' });

    expect(navigateByUrl).toHaveBeenCalledWith('/payments');
  });
});
