import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { App } from './app';
import { routes } from './app.routes';
import { API_INTERCEPTORS } from './core/http/api-interceptors';
import { RETRY_CONFIG } from './core/http/retry.interceptor';

// Whole app (shell + real routes and guard) + the real interceptor chain WITH
// retries on (2 retries, short 10 ms / 20 ms backoff so the test runs on real
// timers). Only the network is faked (HttpTestingController). Each test starts
// signed out at /quotes, so the guard sends it to /login first.
describe('App over the HTTP chain (auth + error + retry)', () => {
  let fixture: ComponentFixture<App>;
  let httpMock: HttpTestingController;

  const el = () => fixture.nativeElement as HTMLElement;
  const byTestId = (id: string) => el().querySelector(`[data-testid="${id}"]`);
  const LIST = '/api/quotes?page=1&size=10';

  async function settle(ms = 0): Promise<void> {
    await new Promise((resolve) => setTimeout(resolve, ms));
    await fixture.whenStable();
  }

  async function typeInto(selector: string, value: string): Promise<void> {
    const input = el().querySelector(selector) as HTMLInputElement;
    input.value = value;
    input.dispatchEvent(new Event('input'));
    await settle();
  }

  async function signIn(): Promise<void> {
    await typeInto('#signin-email', 'test@example.com');
    await typeInto('#signin-password', 'TestPassword123!');
    (byTestId('sign-in-submit') as HTMLButtonElement).click();
    await settle();
    const login = httpMock.expectOne('/api/auth/login');
    expect(login.request.headers.has('Authorization')).toBe(false); // nothing to attach yet
    login.flush({ access_token: 'jwt-abc', refresh_token: 'rt', expires_in: 900 });
    await settle();
    await settle();
    expect(TestBed.inject(Router).url).toBe('/quotes'); // back from /login via returnUrl
  }

  async function submitQuote(author: string, text: string): Promise<void> {
    await typeInto('#quote-author', author);
    await typeInto('#quote-text', text);
    (byTestId('create-submit') as HTMLButtonElement).click();
    await settle();
  }

  beforeEach(async () => {
    TestBed.configureTestingModule({
      imports: [App],
      providers: [
        provideRouter(routes),
        provideHttpClient(withInterceptors(API_INTERCEPTORS)),
        provideHttpClientTesting(),
        { provide: RETRY_CONFIG, useValue: { maxRetries: 2, baseDelayMs: 10 } },
      ],
    });
    httpMock = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(App);
    fixture.autoDetectChanges();
    await TestBed.inject(Router).navigateByUrl('/quotes');
    await settle();
    expect(TestBed.inject(Router).url).toBe('/login?returnUrl=%2Fquotes');
    httpMock.expectNone(LIST); // the guard stopped the list request
    await signIn();
  });

  afterEach(() => httpMock.verify());

  it('API unavailable: keeps "Loading" while retrying, then shows the network error after 3 attempts', async () => {
    httpMock.expectOne(LIST).error(new ProgressEvent('error'), { status: 0, statusText: '' });
    await settle();
    expect(byTestId('loading')).not.toBeNull(); // waiting to retry, still loading

    await settle(15);
    httpMock.expectOne(LIST).error(new ProgressEvent('error'), { status: 0, statusText: '' });
    await settle(25);
    httpMock.expectOne(LIST).error(new ProgressEvent('error'), { status: 0, statusText: '' });
    await settle(50);

    httpMock.expectNone(LIST);
    expect(byTestId('loading')).toBeNull();
    expect(byTestId('error')?.getAttribute('role')).toBe('alert');
    expect(byTestId('error')?.textContent).toContain('Cannot reach the Quotes API');
  });

  it('a transient 503 on the list recovers by itself on the retry', async () => {
    httpMock.expectOne(LIST).flush(null, { status: 503, statusText: 'Service Unavailable' });
    await settle(15);
    httpMock.expectOne(LIST).flush([
      { id: 1, ownerId: '1', author: 'Ada Lovelace', text: 'That brain of mine…', isDeleted: false, createdAt: '2026-12-23T10:48:22.0564598Z' },
    ]);
    await settle();
    expect(byTestId('error')).toBeNull();
    expect(el().querySelectorAll('[data-testid="quote"]').length).toBe(1);
  });

  it('attaches the JWT to the list GET and to POST /api/quotes, never to the login call', async () => {
    const list = httpMock.expectOne(LIST);
    expect(list.request.headers.get('Authorization')).toBe('Bearer jwt-abc');
    list.flush([]);
    await settle();

    await submitQuote('Ada Lovelace', 'That brain of mine is something more than merely mortal.');

    const post = httpMock.expectOne((r) => r.method === 'POST' && r.url === '/api/quotes');
    expect(post.request.headers.get('Authorization')).toBe('Bearer jwt-abc');
    expect(post.request.body).toEqual({
      author: 'Ada Lovelace',
      text: 'That brain of mine is something more than merely mortal.',
    });
    post.flush(
      { id: 1, ownerId: '1', author: 'Ada Lovelace', text: 'That brain of mine is something more than merely mortal.', isDeleted: false, createdAt: '2026-12-23T10:48:22.0564598Z' },
      { status: 201, statusText: 'Created' },
    );
    await settle();
    httpMock.expectOne(LIST).flush([]); // list reloads after a create
    await settle();
  });

  it('POST is not retried: a 500 on save sends exactly one request, even with retries on', async () => {
    httpMock.expectOne(LIST).flush([]);
    await settle();
    await submitQuote('A', 'T');

    httpMock
      .expectOne((r) => r.method === 'POST' && r.url === '/api/quotes')
      .flush(
        { title: 'An unexpected error occurred.', status: 500, detail: 'Please try again later.' },
        { status: 500, statusText: 'Internal Server Error' },
      );
    await settle(100); // far longer than both backoff waits

    httpMock.expectNone((r) => r.method === 'POST');
    expect(byTestId('create-error')?.textContent).toContain('Something went wrong while saving the quote');
  });

  it('400 ValidationProblemDetails (real API body) shows each field message on its field', async () => {
    httpMock.expectOne(LIST).flush([]);
    await settle();
    // Client rules would block blank values, so send values the client accepts
    // and let the API answer with its recorded 400 body.
    await submitQuote('x', 'y');

    httpMock.expectOne((r) => r.method === 'POST' && r.url === '/api/quotes').flush(
      {
        type: 'https://tools.ietf.org/html/rfc9110#section-15.5.1',
        title: 'One or more validation errors occurred.',
        status: 400,
        errors: { author: ['Author is required.'], text: ['Quote text is required.'] },
        traceId: '00-2fa071d760550679441cfee3652ad3ab-c098442b7d4023ca-03',
      },
      { status: 400, statusText: 'Bad Request' },
    );
    await settle();

    expect(byTestId('author-error')?.textContent?.trim()).toBe('Author is required.');
    expect(byTestId('text-error')?.textContent?.trim()).toBe('Quote text is required.');
    expect(el().querySelector('#quote-author')?.getAttribute('aria-invalid')).toBe('true');
    expect(byTestId('create-retry')).toBeNull(); // the same input would fail again
  });

  it('401 on save (expired token) is not retried and asks the user to sign in', async () => {
    httpMock.expectOne(LIST).flush([]);
    await settle();
    await submitQuote('A', 'T');

    httpMock
      .expectOne((r) => r.method === 'POST' && r.url === '/api/quotes')
      .flush(null, { status: 401, statusText: 'Unauthorized' });
    await settle(100);

    httpMock.expectNone((r) => r.method === 'POST');
    expect(byTestId('create-error')?.textContent).toContain('You are not signed in');
    expect(byTestId('create-sign-in')).not.toBeNull();
    expect(byTestId('sign-in-form')).not.toBeNull(); // session cleared: inline sign-in shown
    expect(TestBed.inject(Router).url).toBe('/quotes'); // stays, so typed values are kept
    httpMock.expectNone((r) => r.method === 'GET' && r.url === '/api/quotes'); // no stray reload
  });

  it('403 on save shows the permission message, with no retry button', async () => {
    httpMock.expectOne(LIST).flush([]);
    await settle();
    await submitQuote('A', 'T');

    httpMock
      .expectOne((r) => r.method === 'POST' && r.url === '/api/quotes')
      .flush(null, { status: 403, statusText: 'Forbidden' });
    await settle(100);

    httpMock.expectNone((r) => r.method === 'POST');
    expect(byTestId('create-error')?.textContent).toContain('does not have permission');
    expect(byTestId('create-retry')).toBeNull();
  });
});
