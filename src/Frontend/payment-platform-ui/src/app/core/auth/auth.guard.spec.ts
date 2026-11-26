import { TestBed } from '@angular/core/testing';
import { Router, UrlTree, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';

import { provideAuthStub } from '../../testing/auth-testing';
import { authGuard } from './auth.guard';

describe('authGuard', () => {
  function setup(signedIn: boolean) {
    const { stub, provider } = provideAuthStub(signedIn);
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          { path: 'private', canActivate: [authGuard], children: [] },
          { path: 'login', children: [] },
        ]),
        provider,
      ],
    });
    return stub;
  }

  it('lets a signed-in user through', async () => {
    setup(true);
    const harness = await RouterTestingHarness.create();

    await harness.navigateByUrl('/private');

    expect(TestBed.inject(Router).url).toBe('/private');
  });

  it('sends a signed-out user to sign in, remembering where they were going', async () => {
    setup(false);
    const harness = await RouterTestingHarness.create();

    await harness.navigateByUrl('/private?tab=2');

    const url = TestBed.inject(Router).parseUrl(TestBed.inject(Router).url);
    expect(url.root.children['primary'].segments.map((s) => s.path)).toEqual(['login']);
    expect(url.queryParams['returnUrl']).toBe('/private?tab=2');
  });

  it('returns a UrlTree rather than navigating imperatively, so the redirect is part of the same navigation', () => {
    setup(false);

    const result = TestBed.runInInjectionContext(() => authGuard({} as never, { url: '/private' } as never));

    expect(result).toBeInstanceOf(UrlTree);
  });
});
