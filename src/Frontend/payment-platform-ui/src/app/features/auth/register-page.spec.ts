import { HttpErrorResponse } from '@angular/common/http';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { Subject, of, throwError } from 'rxjs';
import { vi } from 'vitest';

import { AuthService } from '../../core/auth/auth.service';
import { NotificationService } from '../../core/notifications/notification.service';
import { authStub } from '../../testing/auth-testing';
import { RegisterPage } from './register-page';

type Stub = ReturnType<typeof authStub> & { register: ReturnType<typeof vi.fn> };

describe('RegisterPage', () => {
  let stub: Stub;
  let navigateByUrl: ReturnType<typeof vi.spyOn>;

  async function render(returnUrl?: string) {
    stub = { ...authStub(false), register: vi.fn(() => of(undefined)) } as Stub;
    await TestBed.configureTestingModule({
      imports: [RegisterPage],
      providers: [provideRouter([{ path: '**', children: [] }]), { provide: AuthService, useValue: stub }],
    }).compileComponents();
    navigateByUrl = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);

    const fixture = TestBed.createComponent(RegisterPage);
    if (returnUrl !== undefined) {
      fixture.componentRef.setInput('returnUrl', returnUrl);
    }
    fixture.detectChanges();
    await fixture.whenStable();
    return fixture;
  }

  const el = (f: ComponentFixture<RegisterPage>) => f.nativeElement as HTMLElement;
  const input = (f: ComponentFixture<RegisterPage>, id: string) => el(f).querySelector<HTMLInputElement>(`#${id}`)!;

  function fill(f: ComponentFixture<RegisterPage>, email: string, password: string, confirm: string = password) {
    for (const [id, value] of [['email', email], ['password', password], ['confirm-password', confirm]]) {
      input(f, id).value = value;
      input(f, id).dispatchEvent(new Event('input'));
    }
  }

  async function submit(f: ComponentFixture<RegisterPage>) {
    el(f).querySelector('form')!.dispatchEvent(new Event('submit'));
    f.detectChanges();
    await f.whenStable();
    f.detectChanges();
  }

  const GOOD = 'a-long-enough-password';

  it('has a heading, labelled fields, and password inputs that tell password managers they are new passwords', async () => {
    const f = await render();

    expect(el(f).querySelector('h1')?.textContent).toBe('Create an account');
    expect(el(f).querySelector('label[for="email"]')?.textContent).toBe('Email');
    expect(el(f).querySelector('label[for="password"]')?.textContent).toBe('Password');
    expect(el(f).querySelector('label[for="confirm-password"]')?.textContent).toBe('Confirm password');
    expect(input(f, 'password').getAttribute('autocomplete')).toBe('new-password');
    expect(input(f, 'confirm-password').getAttribute('autocomplete')).toBe('new-password');
  });

  it('states the password rule up front and ties it to the field', async () => {
    const f = await render();

    expect(el(f).querySelector('#password-hint')?.textContent).toContain('At least 12 characters');
    expect(input(f, 'password').getAttribute('aria-describedby')).toBe('password-hint');
  });

  it('shows no errors before the user interacts', async () => {
    const f = await render();

    expect(el(f).querySelector('.field-error')).toBeNull();
  });

  it('reveals every problem at once on an empty submit, and sends nothing', async () => {
    const f = await render();

    await submit(f);

    expect(stub.register).not.toHaveBeenCalled();
    expect(el(f).querySelector('#email-error')?.textContent).toContain('Enter your email address');
    expect(el(f).querySelector('#password-error')?.textContent).toContain('Choose a password');
    expect(el(f).querySelector('#confirm-error')?.textContent).toContain('Type your password again');
  });

  it('asks for a valid email address', async () => {
    const f = await render();
    fill(f, 'nope', GOOD);

    await submit(f);

    expect(el(f).querySelector('#email-error')?.textContent).toContain('valid email');
    expect(stub.register).not.toHaveBeenCalled();
  });

  it('rejects a password shorter than the rule, linking both the hint and the error to the field', async () => {
    const f = await render();
    fill(f, 'ada@example.com', 'short');

    await submit(f);

    expect(el(f).querySelector('#password-error')?.textContent).toContain('at least 12 characters');
    expect(input(f, 'password').getAttribute('aria-invalid')).toBe('true');
    expect(input(f, 'password').getAttribute('aria-describedby')).toBe('password-hint password-error');
    expect(stub.register).not.toHaveBeenCalled();
  });

  it('refuses mismatched passwords with an error tied to the confirmation field', async () => {
    const f = await render();
    fill(f, 'ada@example.com', GOOD, GOOD + 'x');

    await submit(f);

    expect(el(f).querySelector('#confirm-error')?.textContent).toContain('do not match');
    expect(input(f, 'confirm-password').getAttribute('aria-invalid')).toBe('true');
    expect(input(f, 'confirm-password').getAttribute('aria-describedby')).toBe('confirm-error');
    expect(stub.register).not.toHaveBeenCalled();
  });

  it('creates the account, then signs the new user in, then goes to the wallet', async () => {
    const f = await render();
    fill(f, 'ada@example.com', GOOD);

    await submit(f);

    expect(stub.register).toHaveBeenCalledWith('ada@example.com', GOOD);
    expect(stub.login).toHaveBeenCalledWith('ada@example.com', GOOD);
    expect(navigateByUrl).toHaveBeenCalledWith('/wallet');
    // Never the other way round: signing in needs the account to exist first.
    expect(stub.register.mock.invocationCallOrder[0]).toBeLessThan(stub.login.mock.invocationCallOrder[0]);
  });

  it('goes where the user was headed, when that is a path within the app', async () => {
    const f = await render('/payments');
    fill(f, 'ada@example.com', GOOD);

    await submit(f);

    expect(navigateByUrl).toHaveBeenCalledWith('/payments');
  });

  it.each(['https://evil.example', '//evil.example', '/\\evil.example'])('refuses the off-site returnUrl %s', async (returnUrl) => {
    const f = await render(returnUrl);
    fill(f, 'ada@example.com', GOOD);

    await submit(f);

    expect(navigateByUrl).toHaveBeenCalledWith('/wallet');
  });

  it('shows the server reason (for example, the email is taken) and re-enables the form', async () => {
    const f = await render();
    stub.register.mockReturnValue(
      throwError(() => new HttpErrorResponse({ status: 409, error: { title: 'Registration failed', detail: 'Email is already registered.' } })),
    );
    fill(f, 'ada@example.com', GOOD);

    await submit(f);

    expect(el(f).querySelector('[role="alert"]')?.textContent).toContain('Email is already registered.');
    expect(el(f).querySelector<HTMLButtonElement>('button[type="submit"]')!.disabled).toBe(false);
    expect(stub.login).not.toHaveBeenCalled();
    expect(navigateByUrl).not.toHaveBeenCalled();
  });

  it('explains a failure to reach the server', async () => {
    const f = await render();
    stub.register.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 0 })));
    fill(f, 'ada@example.com', GOOD);

    await submit(f);

    expect(el(f).querySelector('[role="alert"]')?.textContent).toMatch(/cannot reach the server/i);
  });

  it('sends the user to sign in, with an explanation, if signing in fails after the account was created', async () => {
    const f = await render('/payments');
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
    stub.login.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 429 })));
    fill(f, 'ada@example.com', GOOD);

    await submit(f);

    // The account exists, so registering again would only say the email is taken: do not strand them here.
    expect(stub.register).toHaveBeenCalledOnce();
    expect(navigate).toHaveBeenCalledWith(['/login'], { queryParams: { returnUrl: '/payments' } });
    const [toast] = TestBed.inject(NotificationService).toasts();
    expect(toast.message).toContain('Your account was created');
    expect(toast.message).toMatch(/too many attempts/i);
    expect(navigateByUrl).not.toHaveBeenCalled();
  });

  it('disables the button while working so a double click cannot register twice', async () => {
    const f = await render();
    stub.register.mockReturnValue(new Subject<void>());
    fill(f, 'ada@example.com', GOOD);

    await submit(f);

    const button = el(f).querySelector<HTMLButtonElement>('button[type="submit"]')!;
    expect(button.disabled).toBe(true);
    expect(button.textContent).toContain('Creating account');
    expect(el(f).querySelector('form')!.getAttribute('aria-busy')).toBe('true');
  });

  it('links to sign in, carrying the returnUrl along', async () => {
    const f = await render('/payments');

    expect(el(f).querySelector('.alt a')?.getAttribute('href')).toBe('/login?returnUrl=%2Fpayments');
  });

  it('keeps its alert region in the DOM when empty', async () => {
    const f = await render();

    expect(el(f).querySelector('[role="alert"]')).not.toBeNull();
    expect(el(f).querySelector('[role="alert"]')?.textContent?.trim()).toBe('');
  });
});
