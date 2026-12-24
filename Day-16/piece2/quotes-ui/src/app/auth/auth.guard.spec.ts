import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import {
  ActivatedRouteSnapshot,
  GuardResult,
  MaybeAsync,
  Router,
  RouterStateSnapshot,
  UrlTree,
  provideRouter,
} from '@angular/router';
import { authGuard } from './auth.guard';
import { AuthService, SESSION_STORAGE_KEY } from './auth.service';
import { DEFAULT_RETURN_URL, safeReturnUrl } from './return-url';

describe('authGuard', () => {
  function runGuard(url: string): MaybeAsync<GuardResult> {
    return TestBed.runInInjectionContext(() =>
      authGuard({} as ActivatedRouteSnapshot, { url } as RouterStateSnapshot),
    );
  }

  function configure(): void {
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideHttpClient(), provideHttpClientTesting()],
    });
  }

  it('allows a signed-in user', () => {
    sessionStorage.setItem(
      SESSION_STORAGE_KEY,
      JSON.stringify({ email: 'a@b.c', accessToken: 'jwt', expiresAt: Date.now() + 60_000 }),
    );
    configure();
    expect(runGuard('/quotes/5')).toBe(true);
  });

  it('redirects a signed-out user to /login with the requested URL as returnUrl', () => {
    configure();
    const result = runGuard('/quotes/5?x=1');
    expect(result).toBeInstanceOf(UrlTree);
    expect(TestBed.inject(Router).serializeUrl(result as UrlTree)).toBe(
      '/login?returnUrl=%2Fquotes%2F5%3Fx%3D1',
    );
  });

  it('redirects, and clears the session, once the access token has expired by the clock', () => {
    sessionStorage.setItem(
      SESSION_STORAGE_KEY,
      JSON.stringify({ email: 'a@b.c', accessToken: 'jwt', expiresAt: Date.now() + 60_000 }),
    );
    configure();
    const auth = TestBed.inject(AuthService);
    expect(auth.isSignedIn()).toBe(true);

    const clock = vi.spyOn(Date, 'now').mockReturnValue(Date.now() + 60_000);
    try {
      expect(runGuard('/quotes')).toBeInstanceOf(UrlTree);
      expect(auth.isSignedIn()).toBe(false);
      expect(sessionStorage.getItem(SESSION_STORAGE_KEY)).toBeNull();
    } finally {
      clock.mockRestore();
    }
  });
});

describe('safeReturnUrl', () => {
  it.each(['/quotes', '/quotes/5', '/quotes?page=2', '/quotes/5#top'])('keeps the in-app path %s', (url) => {
    expect(safeReturnUrl(url)).toBe(url);
  });

  it.each([
    null,
    undefined,
    '',
    'quotes',
    '//evil.example',
    '/\\evil.example',
    'https://evil.example/quotes',
    'javascript:alert(1)',
    '/login',
    '/login?returnUrl=%2Fquotes',
  ])('replaces %s with /quotes', (url) => {
    expect(safeReturnUrl(url)).toBe(DEFAULT_RETURN_URL);
  });

  it('does not treat /loginhelp as /login', () => {
    expect(safeReturnUrl('/loginhelp')).toBe('/loginhelp');
  });
});
