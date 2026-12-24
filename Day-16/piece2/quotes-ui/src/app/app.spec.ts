import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import {
  HttpTestingController,
  TestRequest,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { Title } from '@angular/platform-browser';
import { App } from './app';
import { provideAppRouter } from './app.config';
import { LOAD_PAGE } from './navigation-error';
import { routes } from './app.routes';
import { authGuard } from './auth/auth.guard';
import { SESSION_STORAGE_KEY } from './auth/auth.service';
import { API_INTERCEPTORS } from './core/http/api-interceptors';
import { NO_RETRY, RETRY_CONFIG } from './core/http/retry.interceptor';
import { Quote } from './quote.model';

function quote(id: number, author: string, text: string): Quote {
  return { id, ownerId: '1', author, text, isDeleted: false, createdAt: '2026-12-23T10:48:22.0564598Z' };
}

const SAMPLE: Quote[] = [
  quote(1, 'Ada Lovelace', 'That brain of mine is something more than merely mortal.'),
  quote(2, 'Seneca', 'Luck is what happens when preparation meets opportunity.'),
];

function storeSession(expiresAt = Date.now() + 900_000): void {
  sessionStorage.setItem(
    SESSION_STORAGE_KEY,
    JSON.stringify({ email: 'test@example.com', accessToken: 'jwt-abc', expiresAt }),
  );
}

describe('app.routes', () => {
  it('lazy-loads the detail route: loadComponent, no eager component', async () => {
    const detail = routes.find((r) => r.path === 'quotes/:id');
    expect(detail?.component).toBeUndefined();
    expect(detail?.loadComponent).toBeTypeOf('function');
    // The import() resolves to the QuoteDetail component class.
    const loaded = await (detail!.loadComponent as () => Promise<unknown>)();
    expect((loaded as { name: string }).name).toContain('QuoteDetail');
  });

  it('protects both quote routes with authGuard, but not /login or the fallback', () => {
    const guarded = routes.filter((r) => r.canActivate?.includes(authGuard)).map((r) => r.path);
    expect(guarded).toEqual(['quotes', 'quotes/:id']);
    expect(routes.at(-1)?.path).toBe('**');
  });
});

// The whole app as main.ts boots it: App shell + the real routes (guard,
// lazy detail, login, fallback) + the real interceptor chain. Only the
// network is faked. Each test creates a fresh app, like a page load, so
// "refresh" = a new app reading sessionStorage at a deep URL.
describe('App routing', () => {
  let fixture: ComponentFixture<App>;
  let httpMock: HttpTestingController;
  let router: Router;

  const el = () => fixture.nativeElement as HTMLElement;
  const byTestId = (id: string) => el().querySelector(`[data-testid="${id}"]`);
  const text = (id: string) => byTestId(id)?.textContent?.trim() ?? '';
  const isQuotesApi = (r: { url: string }) => r.url.startsWith('/api/quotes');

  async function settle(): Promise<void> {
    for (let i = 0; i < 3; i++) {
      await new Promise((resolve) => setTimeout(resolve));
      await fixture.whenStable();
    }
  }

  async function start(url: string): Promise<void> {
    TestBed.configureTestingModule({
      providers: [
        provideRouter(routes),
        provideHttpClient(withInterceptors(API_INTERCEPTORS)),
        provideHttpClientTesting(),
        { provide: RETRY_CONFIG, useValue: NO_RETRY },
      ],
    });
    httpMock = TestBed.inject(HttpTestingController);
    router = TestBed.inject(Router);
    fixture = TestBed.createComponent(App);
    fixture.autoDetectChanges();
    await router.navigateByUrl(url);
    await settle();
  }

  function expectList(): TestRequest {
    return httpMock.expectOne((r) => r.method === 'GET' && r.urlWithParams === '/api/quotes?page=1&size=10');
  }

  function expectDetail(id: number): TestRequest {
    return httpMock.expectOne((r) => r.method === 'GET' && r.url === `/api/quotes/${id}`);
  }

  async function typeInto(selector: string, value: string): Promise<void> {
    const input = el().querySelector(selector) as HTMLInputElement;
    input.value = value;
    input.dispatchEvent(new Event('input'));
    await settle();
  }

  async function signInOnLoginPage(): Promise<void> {
    await typeInto('#signin-email', 'test@example.com');
    await typeInto('#signin-password', 'TestPassword123!');
    (byTestId('sign-in-submit') as HTMLButtonElement).click();
    await settle();
    httpMock
      .expectOne('/api/auth/login')
      .flush({ access_token: 'jwt-new', refresh_token: 'rt', expires_in: 900 });
    await settle();
  }

  afterEach(() => httpMock.verify());

  // ---- Signed in ----

  it('"/" redirects to /quotes, which loads the list', async () => {
    storeSession();
    await start('/');
    expect(router.url).toBe('/quotes');
    expectList().flush(SAMPLE);
    await settle();
    expect(el().querySelectorAll('[data-testid="quote"]').length).toBe(2);
    expect(text('signed-in')).toContain('test@example.com');
    expect(TestBed.inject(Title).getTitle()).toBe('Quotes');
  });

  it('selecting a quote navigates to /quotes/2, lazy-loads the detail and fetches id 2', async () => {
    storeSession();
    await start('/quotes');
    expectList().flush(SAMPLE);
    await settle();

    (el().querySelectorAll('[data-testid="quote-link"]')[1] as HTMLAnchorElement).click();
    await settle();

    expect(router.url).toBe('/quotes/2');
    const req = expectDetail(2);
    expect(req.request.headers.get('Authorization')).toBe('Bearer jwt-abc');
    req.flush(SAMPLE[1]);
    await settle();
    expect(text('detail-author')).toContain('Seneca');
    expect(TestBed.inject(Title).getTitle()).toBe('Quote · Quotes');
    // Focus moved to the new page's heading for keyboard / screen-reader users.
    expect(document.activeElement?.textContent).toBe('Quote details');
  });

  // Piece 2 bug (QuotesStore): the store outlives the pages, so a quote seen
  // before must still be checked with the API when it is opened again; it may
  // have been soft-deleted (DELETE /api/quotes/{id}) in the meantime.
  it('opening a quote again (list -> detail -> list -> same detail) checks it with the API: deleted -> "not found"', async () => {
    storeSession();
    await start('/quotes');
    expectList().flush(SAMPLE);
    await settle();

    (el().querySelectorAll('[data-testid="quote-link"]')[1] as HTMLAnchorElement).click();
    await settle();
    expectDetail(2).flush(SAMPLE[1]);
    await settle();
    expect(text('detail-author')).toContain('Seneca');

    (byTestId('back-to-quotes') as HTMLAnchorElement).click();
    await settle();
    expect(router.url).toBe('/quotes');
    expect(byTestId('loading')).toBeNull(); // the list stays on screen
    expectList().flush(SAMPLE); // background check of the list
    await settle();

    (el().querySelectorAll('[data-testid="quote-link"]')[1] as HTMLAnchorElement).click();
    await settle();
    expect(router.url).toBe('/quotes/2');
    expect(text('detail-author')).toContain('Seneca'); // shown at once, no "Loading…"
    expectDetail(2).flush(null, { status: 404, statusText: 'Not Found' });
    await settle();
    expect(text('detail-not-found')).toContain('Quote 2 was not found');
  });

  it('paging (query-only change) keeps focus on the Next button, not the page heading', async () => {
    storeSession();
    await start('/quotes');
    expectList().flush(Array.from({ length: 10 }, (_, i) => quote(i + 1, `A${i + 1}`, `T${i + 1}`)));
    await settle();

    const next = el().querySelector('nav.pager button:last-of-type') as HTMLButtonElement;
    next.focus();
    next.click();
    await settle();

    expect(router.url).toBe('/quotes?page=2');
    httpMock.expectOne((r) => r.urlWithParams === '/api/quotes?page=2&size=10').flush([]);
    await settle();
    expect(document.activeElement).toBe(next);
  });

  it('refreshing a detail URL (new app, session in sessionStorage) shows that quote', async () => {
    storeSession();
    await start('/quotes/2');
    expect(router.url).toBe('/quotes/2');
    expectDetail(2).flush(SAMPLE[1]);
    await settle();
    expect(text('detail-author')).toContain('Seneca');
    httpMock.expectNone((r) => r.url === '/api/quotes'); // the list is not needed
  });

  it('/quotes/abc: invalid id message and no API request', async () => {
    storeSession();
    await start('/quotes/abc');
    expect(text('detail-invalid')).toContain('"abc" is not a valid quote id');
    httpMock.expectNone(isQuotesApi);
  });

  it('/quotes/99999: the 404 is shown as "not found"', async () => {
    storeSession();
    await start('/quotes/99999');
    expectDetail(99999).flush(null, { status: 404, statusText: 'Not Found' });
    await settle();
    expect(text('detail-not-found')).toContain('Quote 99999 was not found');
  });

  it('an unknown URL shows the not-found page and keeps the URL', async () => {
    storeSession();
    await start('/no/such/page');
    expect(router.url).toBe('/no/such/page');
    expect(byTestId('not-found')).not.toBeNull();
    httpMock.expectNone(isQuotesApi);
  });

  it('opening /login while signed in goes straight to /quotes', async () => {
    storeSession();
    await start('/login');
    expect(router.url).toBe('/quotes');
    expectList().flush([]);
  });

  it('Sign out (header) revokes nothing after a reload, forgets the session and goes to /login', async () => {
    storeSession();
    await start('/quotes');
    expectList().flush(SAMPLE);
    await settle();

    (byTestId('sign-out') as HTMLButtonElement).click();
    await settle();

    expect(router.url).toBe('/login');
    expect(byTestId('sign-out')).toBeNull();
    expect(sessionStorage.getItem(SESSION_STORAGE_KEY)).toBeNull();
    // Restored session: no refresh token in memory, so no logout call.
    httpMock.expectNone('/api/auth/logout');

    await router.navigateByUrl('/quotes/1');
    await settle();
    expect(router.url).toBe('/login?returnUrl=%2Fquotes%2F1');
  });

  // ---- Signed out: the guard ----

  it('signed out: /quotes redirects to /login?returnUrl=%2Fquotes and calls no quotes API', async () => {
    await start('/quotes');
    expect(router.url).toBe('/login?returnUrl=%2Fquotes');
    expect(byTestId('sign-in-form')).not.toBeNull();
    expect(byTestId('sign-out')).toBeNull();
    httpMock.expectNone(isQuotesApi);
  });

  it('signed out: /quotes/2 -> /login, sign in -> back on /quotes/2 with that quote', async () => {
    await start('/quotes/2');
    expect(router.url).toBe('/login?returnUrl=%2Fquotes%2F2');
    httpMock.expectNone(isQuotesApi);

    await signInOnLoginPage();

    expect(router.url).toBe('/quotes/2');
    const req = expectDetail(2);
    expect(req.request.headers.get('Authorization')).toBe('Bearer jwt-new');
    req.flush(SAMPLE[1]);
    await settle();
    expect(text('detail-author')).toContain('Seneca');
    expect(text('signed-in')).toContain('test@example.com');
  });

  it('signed out: /login without returnUrl goes to /quotes after sign-in', async () => {
    await start('/login');
    await signInOnLoginPage();
    expect(router.url).toBe('/quotes');
    expectList().flush([]);
  });

  it.each(['//evil.example', '/\\evil.example', 'https://evil.example/', '/login'])(
    'an unsafe returnUrl (%s) is ignored: goes to /quotes',
    async (returnUrl) => {
      await start(`/login?returnUrl=${encodeURIComponent(returnUrl)}`);
      await signInOnLoginPage();
      expect(router.url).toBe('/quotes');
      expectList().flush([]);
    },
  );

  it('an expired stored session is not restored: redirected to /login', async () => {
    storeSession(Date.now() - 1);
    await start('/quotes/2');
    expect(router.url).toBe('/login?returnUrl=%2Fquotes%2F2');
    expect(sessionStorage.getItem(SESSION_STORAGE_KEY)).toBeNull();
    httpMock.expectNone(isQuotesApi);
  });

  it('a session that expires while the app is open: the next guarded navigation goes to /login', async () => {
    storeSession(Date.now() + 60_000);
    await start('/quotes');
    expectList().flush(SAMPLE);
    await settle();

    const later = Date.now() + 61_000;
    const clock = vi.spyOn(Date, 'now').mockReturnValue(later);
    try {
      (el().querySelectorAll('[data-testid="quote-link"]')[0] as HTMLAnchorElement).click();
      await settle();
      expect(router.url).toBe('/login?returnUrl=%2Fquotes%2F1');
      expect(byTestId('sign-out')).toBeNull(); // the expired session was cleared
      httpMock.expectNone(isQuotesApi);
    } finally {
      clock.mockRestore();
    }
  });
});

// The lazy detail chunk cannot be downloaded (offline, flaky network, or a tab
// opened before a redeploy asking for a chunk file that no longer exists).
// The real routes, except that the detail's import() rejects the way Chrome
// reports it; the real Router features from provideAppRouter().
describe('App when the lazy detail page cannot be loaded', () => {
  let fixture: ComponentFixture<App>;
  let httpMock: HttpTestingController;
  let router: Router;
  let loadPage: ReturnType<typeof vi.fn>;

  const el = () => fixture.nativeElement as HTMLElement;
  const byTestId = (id: string) => el().querySelector(`[data-testid="${id}"]`);

  async function settle(): Promise<void> {
    for (let i = 0; i < 3; i++) {
      await new Promise((resolve) => setTimeout(resolve));
      await fixture.whenStable();
    }
  }

  beforeEach(async () => {
    storeSession();
    const brokenRoutes = routes.map((route) =>
      route.path === 'quotes/:id'
        ? {
            ...route,
            loadComponent: () =>
              Promise.reject(
                new TypeError('Failed to fetch dynamically imported module: http://localhost/chunk-OLD.js'),
              ),
          }
        : route,
    );
    loadPage = vi.fn();
    TestBed.configureTestingModule({
      providers: [
        provideAppRouter(brokenRoutes),
        provideHttpClient(withInterceptors(API_INTERCEPTORS)),
        provideHttpClientTesting(),
        { provide: RETRY_CONFIG, useValue: NO_RETRY },
        { provide: LOAD_PAGE, useValue: loadPage },
      ],
    });
    httpMock = TestBed.inject(HttpTestingController);
    router = TestBed.inject(Router);
    fixture = TestBed.createComponent(App);
    fixture.autoDetectChanges();
    await router.navigateByUrl('/quotes');
    await settle();
    httpMock
      .expectOne((r) => r.urlWithParams === '/api/quotes?page=1&size=10')
      .flush([quote(3, 'Steve Jobs', 'Stay hungry, stay foolish.')]);
    await settle();
  });

  afterEach(() => httpMock.verify());

  async function clickQuote(): Promise<void> {
    (el().querySelector('[data-testid="quote-link"]') as HTMLAnchorElement).click();
    await settle();
  }

  it('clicking a quote shows an alert instead of silently doing nothing', async () => {
    expect(byTestId('navigation-error')).toBeNull();
    await clickQuote();

    expect(router.url).toBe('/quotes'); // the navigation failed, the list stays
    const alert = byTestId('navigation-error');
    expect(alert?.getAttribute('role')).toBe('alert');
    expect(alert?.textContent).toContain('This page could not be opened');
    httpMock.expectNone((r) => r.url === '/api/quotes/3'); // no page code ran
  });

  it('Reload does a full page load of the page the user wanted', async () => {
    await clickQuote();
    (byTestId('navigation-error-reload') as HTMLButtonElement).click();
    expect(loadPage).toHaveBeenCalledWith('/quotes/3');
  });

  it('a later navigation that works removes the alert', async () => {
    await clickQuote();
    expect(byTestId('navigation-error')).not.toBeNull();

    await router.navigateByUrl('/no/such/page');
    await settle();
    expect(byTestId('navigation-error')).toBeNull();
    expect(byTestId('not-found')).not.toBeNull();
  });
});
