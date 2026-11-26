import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';

import { App } from './app';
import { routes } from './app.routes';

describe('App shell', () => {
  async function render() {
    await TestBed.configureTestingModule({ imports: [App], providers: [provideRouter(routes)] }).compileComponents();
    const fixture = TestBed.createComponent(App);
    document.body.appendChild(fixture.nativeElement); // focus() only works on attached elements
    await TestBed.inject(Router).navigateByUrl('/wallet');
    fixture.detectChanges();
    await fixture.whenStable();
    return fixture;
  }

  afterEach(() => {
    document.body.replaceChildren();
  });

  it('exposes the landmarks screen readers navigate by: banner, primary navigation, main, contentinfo', async () => {
    const fixture = await render();
    const root: HTMLElement = fixture.nativeElement;

    expect(root.querySelector('header')).not.toBeNull();
    expect(root.querySelector('nav[aria-label="Primary"]')).not.toBeNull();
    expect(root.querySelector('main#main')).not.toBeNull();
    expect(root.querySelector('footer')).not.toBeNull();
  });

  it('puts a skip link first in the tab order', async () => {
    const fixture = await render();
    const first = (fixture.nativeElement as HTMLElement).querySelector('a, button, input');

    expect(first?.classList.contains('skip-link')).toBe(true);
  });

  it('skip link moves focus to the main region instead of navigating', async () => {
    const fixture = await render();
    const root: HTMLElement = fixture.nativeElement;
    const link = root.querySelector<HTMLAnchorElement>('.skip-link')!;

    link.click();

    expect(document.activeElement).toBe(root.querySelector('main'));
  });

  it('links to the wallet and payments and marks the current page for assistive technology', async () => {
    const fixture = await render();
    const root: HTMLElement = fixture.nativeElement;

    const wallet = root.querySelector<HTMLAnchorElement>('nav a[href="/wallet"]')!;
    expect(wallet.textContent?.trim()).toBe('Wallet');
    expect(wallet.getAttribute('aria-current')).toBe('page');
    expect(root.querySelector('nav a[href="/payments"]')?.getAttribute('aria-current')).toBeNull();
  });

  it('moves focus to the main region after navigating, so keyboard users are not left behind', async () => {
    const fixture = await render();
    const root: HTMLElement = fixture.nativeElement;
    (root.querySelector('nav a[href="/wallet"]') as HTMLElement).focus();

    await TestBed.inject(Router).navigateByUrl('/payments');
    fixture.detectChanges();

    expect(document.activeElement).toBe(root.querySelector('main'));
  });

  it('does not steal focus on the initial load', async () => {
    await TestBed.configureTestingModule({ imports: [App], providers: [provideRouter(routes)] }).compileComponents();
    const fixture = TestBed.createComponent(App);
    document.body.appendChild(fixture.nativeElement);
    const before = document.activeElement;

    await TestBed.inject(Router).navigateByUrl('/wallet');
    fixture.detectChanges();

    expect(document.activeElement).toBe(before);
  });
});

describe('routes', () => {
  beforeEach(() => TestBed.configureTestingModule({ providers: [provideRouter(routes)] }));

  async function visit(url: string) {
    const harness = await RouterTestingHarness.create();
    await harness.navigateByUrl(url);
    return harness;
  }

  it('redirects the root to the wallet', async () => {
    await visit('/');

    expect(TestBed.inject(Router).url).toBe('/wallet');
  });

  it.each([
    ['/login', 'Sign in'],
    ['/wallet', 'Wallet'],
    ['/payments', 'Payments'],
    ['/nowhere/at/all', 'Page not found'],
  ])('%s renders its page heading "%s"', async (url, heading) => {
    const harness = await visit(url);

    expect(harness.routeNativeElement?.querySelector('h1')?.textContent?.trim()).toBe(heading);
  });
});
