import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { vi } from 'vitest';

import { App } from './app';
import { routes } from './app.routes';
import { authStub, provideAuthStub } from './testing/auth-testing';

describe('App shell', () => {
  async function render(signedIn = true) {
    const { stub, provider } = provideAuthStub(signedIn);
    await TestBed.configureTestingModule({
      imports: [App],
      providers: [provideRouter(routes), provider],
    }).compileComponents();
    const fixture = TestBed.createComponent(App);
    document.body.appendChild(fixture.nativeElement); // focus() only works on attached elements
    await TestBed.inject(Router).navigateByUrl(signedIn ? '/wallet' : '/login');
    fixture.detectChanges();
    await fixture.whenStable();
    return { fixture, stub };
  }

  afterEach(() => {
    document.body.replaceChildren();
  });

  it('exposes the landmarks screen readers navigate by: banner, primary navigation, main, contentinfo', async () => {
    const { fixture } = await render();
    const root: HTMLElement = fixture.nativeElement;

    expect(root.querySelector('header')).not.toBeNull();
    expect(root.querySelector('nav[aria-label="Primary"]')).not.toBeNull();
    expect(root.querySelector('main#main')).not.toBeNull();
    expect(root.querySelector('footer')).not.toBeNull();
  });

  it('puts a skip link first in the tab order', async () => {
    const { fixture } = await render();
    const first = (fixture.nativeElement as HTMLElement).querySelector('a, button, input');

    expect(first?.classList.contains('skip-link')).toBe(true);
  });

  it('skip link moves focus to the main region instead of navigating', async () => {
    const { fixture } = await render();
    const root: HTMLElement = fixture.nativeElement;

    root.querySelector<HTMLAnchorElement>('.skip-link')!.click();

    expect(document.activeElement).toBe(root.querySelector('main'));
  });

  it('links to the wallet and payments and marks the current page for assistive technology', async () => {
    const { fixture } = await render();
    const root: HTMLElement = fixture.nativeElement;

    const wallet = root.querySelector<HTMLAnchorElement>('nav a[href="/wallet"]')!;
    expect(wallet.textContent?.trim()).toBe('Wallet');
    expect(wallet.getAttribute('aria-current')).toBe('page');
    expect(root.querySelector('nav a[href="/payments"]')?.getAttribute('aria-current')).toBeNull();
  });

  it('moves focus to the main region after navigating, so keyboard users are not left behind', async () => {
    const { fixture } = await render();
    const root: HTMLElement = fixture.nativeElement;
    (root.querySelector('nav a[href="/wallet"]') as HTMLElement).focus();

    await TestBed.inject(Router).navigateByUrl('/payments');
    fixture.detectChanges();

    expect(document.activeElement).toBe(root.querySelector('main'));
  });

  it('does not steal focus on the initial load', async () => {
    const { provider } = provideAuthStub(true);
    await TestBed.configureTestingModule({ imports: [App], providers: [provideRouter(routes), provider] }).compileComponents();
    const fixture = TestBed.createComponent(App);
    document.body.appendChild(fixture.nativeElement);
    const before = document.activeElement;

    await TestBed.inject(Router).navigateByUrl('/wallet');
    fixture.detectChanges();

    expect(document.activeElement).toBe(before);
  });

  describe('session area', () => {
    it('offers "Sign in" when signed out', async () => {
      const { fixture } = await render(false);
      const session = (fixture.nativeElement as HTMLElement).querySelector('.session')!;

      expect(session.querySelector('a[href="/login"]')?.textContent?.trim()).toBe('Sign in');
      expect(session.querySelector('button')).toBeNull();
    });

    it('shows who is signed in, with a "Sign out" button, when signed in', async () => {
      const { fixture } = await render(true);
      const session = (fixture.nativeElement as HTMLElement).querySelector('.session')!;

      expect(session.querySelector('.session-user')?.textContent?.trim()).toBe('user@example.com');
      expect(session.querySelector('button')?.textContent?.trim()).toBe('Sign out');
      expect(session.querySelector('a[href="/login"]')).toBeNull();
    });

    it('signs out when the button is pressed', async () => {
      const { fixture, stub } = await render(true);

      (fixture.nativeElement as HTMLElement).querySelector<HTMLButtonElement>('.session button')!.click();

      expect(stub.logout).toHaveBeenCalledOnce();
    });

    it('switches to "Sign in" as soon as the session ends', async () => {
      const { fixture, stub } = await render(true);

      stub.setSignedIn(false);
      fixture.detectChanges();

      expect((fixture.nativeElement as HTMLElement).querySelector('.session a[href="/login"]')).not.toBeNull();
    });
  });
});

describe('routes', () => {
  async function visit(url: string, signedIn: boolean) {
    const stub = authStub(signedIn);
    TestBed.configureTestingModule({
      providers: [provideRouter(routes), { provide: (await import('./core/auth/auth.service')).AuthService, useValue: stub }],
    });
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl(url);
    return harness;
  }

  it('redirects the root to the wallet', async () => {
    await visit('/', true);

    expect(TestBed.inject(Router).url).toBe('/wallet');
  });

  it.each([
    ['/wallet', 'Wallet'],
    ['/payments', 'Payments'],
    ['/register', 'Create an account'],
    ['/nowhere/at/all', 'Page not found'],
  ])('%s renders its page heading "%s" for a signed-in user', async (url, heading) => {
    const harness = await visit(url, true);

    expect(harness.routeNativeElement?.querySelector('h1')?.textContent?.trim()).toBe(heading);
  });

  it.each(['/wallet', '/payments'])('%s sends a signed-out user to sign in and remembers the destination', async (url) => {
    const harness = await visit(url, false);

    const current = TestBed.inject(Router).parseUrl(TestBed.inject(Router).url);
    expect(current.root.children['primary'].segments.map((s) => s.path)).toEqual(['login']);
    expect(current.queryParams['returnUrl']).toBe(url);
    expect(harness.routeNativeElement?.querySelector('h1')?.textContent?.trim()).toBe('Sign in');
  });

  it('sends a signed-in user away from the sign-in page, to the wallet', async () => {
    await visit('/login', true);

    // The redirect is issued from the page's ngOnInit, so it lands just after the first navigation settles.
    await vi.waitFor(() => expect(TestBed.inject(Router).url).toBe('/wallet'));
  });

  it('lets a signed-out user reach the sign-in page itself', async () => {
    const harness = await visit('/login', false);

    expect(harness.routeNativeElement?.querySelector('h1')?.textContent?.trim()).toBe('Sign in');
  });
});
