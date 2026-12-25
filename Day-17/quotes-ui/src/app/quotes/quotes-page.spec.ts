import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import {
  HttpTestingController,
  TestRequest,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { SESSION_STORAGE_KEY } from '../auth/auth.service';
import { API_INTERCEPTORS } from '../core/http/api-interceptors';
import { NO_RETRY, RETRY_CONFIG } from '../core/http/retry.interceptor';
import { Quote } from '../quote.model';
import { PAGE_SIZE, QuotesPage, parsePage } from './quotes-page';

function quote(id: number, author: string, text: string): Quote {
  return { id, ownerId: '1', author, text, isDeleted: false, createdAt: '2026-01-01T00:00:00Z' };
}

const SAMPLE: Quote[] = [
  quote(1, 'Marcus Aurelius', 'The happiness of your life depends upon the quality of your thoughts.'),
  quote(2, 'Seneca', 'Luck is what happens when preparation meets opportunity.'),
  quote(3, 'Epictetus', 'It is not what happens to you, but how you react to it that matters.'),
];

const FULL_PAGE = Array.from({ length: PAGE_SIZE }, (_, i) =>
  quote(i + 1, `Author ${i + 1}`, `Text ${i + 1}`),
);

// Stands in for the lazy QuoteDetail: this spec is about the list page.
@Component({ template: '<p data-testid="detail-stub">detail</p>' })
class DetailStub {}

// A signed-in session as AuthService stores it (it restores it on creation).
function storeSession(): void {
  sessionStorage.setItem(
    SESSION_STORAGE_KEY,
    JSON.stringify({ email: 'test@example.com', accessToken: 'jwt-abc', expiresAt: Date.now() + 900_000 }),
  );
}

describe('QuotesPage (/quotes)', () => {
  let harness: RouterTestingHarness;
  let page: QuotesPage;
  let httpMock: HttpTestingController;

  const el = () => harness.fixture.nativeElement as HTMLElement;
  const byTestId = (id: string) => el().querySelector(`[data-testid="${id}"]`);
  const allByTestId = (id: string) => Array.from(el().querySelectorAll(`[data-testid="${id}"]`));
  const router = () => TestBed.inject(Router);

  function expectPageRequest(pageNumber: number): TestRequest {
    return httpMock.expectOne(
      (r) =>
        r.method === 'GET' &&
        r.url === '/api/quotes' &&
        r.params.get('page') === String(pageNumber) &&
        r.params.get('size') === String(PAGE_SIZE),
    );
  }

  async function settle(): Promise<void> {
    await new Promise((resolve) => setTimeout(resolve));
    await harness.fixture.whenStable();
  }

  async function open(url = '/quotes'): Promise<void> {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          { path: 'quotes', component: QuotesPage },
          { path: 'quotes/:id', component: DetailStub },
        ]),
        // The app's real interceptor chain; retries off here (tested in retry.interceptor.spec.ts).
        provideHttpClient(withInterceptors(API_INTERCEPTORS)),
        provideHttpClientTesting(),
        { provide: RETRY_CONFIG, useValue: NO_RETRY },
      ],
    });
    httpMock = TestBed.inject(HttpTestingController);
    harness = await RouterTestingHarness.create();
    page = await harness.navigateByUrl(url, QuotesPage);
    harness.detectChanges(); // runs the fetch effect
  }

  async function loadList(quotes: Quote[] = SAMPLE): Promise<void> {
    expectPageRequest(1).flush(quotes);
    await settle();
  }

  beforeEach(() => storeSession());
  afterEach(() => httpMock.verify());

  it('requests GET /api/quotes?page=1&size=10 on start and shows loading meanwhile', async () => {
    await open();
    const req = expectPageRequest(1);
    expect(req.request.urlWithParams).toBe('/api/quotes?page=1&size=10');
    expect(page.store.status()).toBe('loading');
    expect(byTestId('loading')?.textContent).toContain('Loading quotes');
    req.flush([]);
  });

  it('renders quotes from a successful response, each as a link to /quotes/:id', async () => {
    await open();
    await loadList();

    expect(page.store.status()).toBe('success');
    const items = allByTestId('quote');
    expect(items.length).toBe(3);
    expect(items[0].textContent).toContain('Marcus Aurelius');
    const links = allByTestId('quote-link') as HTMLAnchorElement[];
    expect(links.map((a) => a.getAttribute('href'))).toEqual(['/quotes/1', '/quotes/2', '/quotes/3']);
    expect(byTestId('loading')).toBeNull();
    expect(byTestId('empty')).toBeNull();
  });

  it('selecting a quote navigates to /quotes/:id with its numeric id', async () => {
    await open();
    await loadList();

    (allByTestId('quote-link')[1] as HTMLAnchorElement).click(); // Seneca, id 2
    await settle();

    expect(router().url).toBe('/quotes/2');
    expect(byTestId('detail-stub')).not.toBeNull();
  });

  it('shows the empty state for an empty list', async () => {
    await open();
    await loadList([]);
    expect(allByTestId('quote').length).toBe(0);
    expect(byTestId('empty')?.textContent).toContain('No quotes on this page.');
  });

  it('shows an error state for an HTTP error and retries on demand', async () => {
    await open();
    expectPageRequest(1).flush(
      { type: 'https://tools.ietf.org/html/rfc9110#section-15.6.1', title: 'An unexpected error occurred.', status: 500 },
      { status: 500, statusText: 'Internal Server Error' },
    );
    await settle();

    expect(page.store.status()).toBe('error');
    expect(byTestId('error')?.textContent).toContain('Something went wrong on the server. Please try again later.');
    expect(byTestId('error')?.textContent).not.toContain('An unexpected error occurred.'); // body not shown

    (byTestId('error')!.querySelector('button') as HTMLButtonElement).click();
    await settle();
    expect(byTestId('loading')).not.toBeNull();
    expectPageRequest(1).flush(SAMPLE);
    await settle();
    expect(allByTestId('quote').length).toBe(3);
  });

  it('shows a connection error when the API is unreachable', async () => {
    await open();
    expectPageRequest(1).error(new ProgressEvent('error'), { status: 0, statusText: '' });
    await settle();
    expect(byTestId('error')?.textContent).toContain('Cannot reach the Quotes API');
  });

  it("treats the dev proxy's empty 500 (API not running) as unreachable", async () => {
    await open();
    expectPageRequest(1).flush(null, {
      status: 500,
      statusText: 'Internal Server Error',
      headers: { 'Content-Type': 'text/plain' },
    });
    await settle();
    expect(byTestId('error')?.textContent).toContain('Cannot reach the Quotes API');
  });

  it("shows the API's 400 validation response as an API error", async () => {
    await open();
    expectPageRequest(1).flush(
      { title: 'One or more validation errors occurred.', status: 400, errors: { page: ['Page must be at least 1.'] } },
      { status: 400, statusText: 'Bad Request' },
    );
    await settle();
    expect(byTestId('error')?.textContent).toContain('Some values were not accepted by the Quotes API.');
  });

  it('recomputes filteredQuotes when searchTerm or quotes change', async () => {
    await open();
    await loadList();
    expect(page.store.filteredQuotes().length).toBe(3);

    page.store.setSearchTerm('seneca'); // author, case-insensitive
    expect(page.store.filteredQuotes().map((q) => q.id)).toEqual([2]);
    page.store.setSearchTerm('happen'); // text of quotes 2 and 3
    expect(page.store.filteredQuotes().map((q) => q.id)).toEqual([2, 3]);
    await settle();
    expect(allByTestId('quote').length).toBe(2);
    expect(byTestId('summary')?.textContent).toContain('2 of 3');

    // New data arrives (a reload), the search term stays: filtered again.
    page.store.reload();
    expectPageRequest(1).flush([...SAMPLE, quote(4, 'Seneca', 'We suffer more in imagination than in reality.')]);
    page.store.setSearchTerm('seneca');
    expect(page.store.filteredQuotes().map((q) => q.id)).toEqual([2, 4]);

    page.store.setSearchTerm('nothing matches this');
    await settle();
    expect(byTestId('empty')?.textContent).toContain('match "nothing matches this"');
  });

  it('updates the search term from the input box', async () => {
    await open();
    await loadList();
    const input = el().querySelector('input[type="search"]') as HTMLInputElement;
    input.value = 'epictetus';
    input.dispatchEvent(new Event('input'));
    await settle();
    expect(page.store.searchTerm()).toBe('epictetus');
    expect(allByTestId('quote').length).toBe(1);
  });

  it('tracks list rows by quote.id (a row stays the same DOM node while the search narrows and widens)', async () => {
    await open();
    await loadList();
    const senecaRow = allByTestId('quote')[1];
    page.store.setSearchTerm('seneca');
    await settle();
    expect(allByTestId('quote')).toEqual([senecaRow]);
    page.store.setSearchTerm('');
    await settle();
    expect(allByTestId('quote').length).toBe(3);
    expect(allByTestId('quote')[1]).toBe(senecaRow);
  });

  it('pages forward and back through the ?page= query parameter of the URL', async () => {
    await open();
    await loadList(FULL_PAGE);
    expect(page.store.hasNextPage()).toBe(true);
    expect(page.store.hasPreviousPage()).toBe(false);

    page.nextPage();
    await settle();
    expect(router().url).toBe('/quotes?page=2');
    expectPageRequest(2).flush([quote(11, 'Author 11', 'Text 11')]);
    await settle();
    expect(byTestId('page')?.textContent).toContain('Page 2');
    expect(page.store.hasNextPage()).toBe(false); // short page = last page

    page.nextPage(); // ignored
    await settle();
    httpMock.expectNone('/api/quotes?page=3&size=10');

    page.previousPage();
    await settle();
    expect(router().url).toBe('/quotes'); // page 1 has no query parameter
    expectPageRequest(1).flush(FULL_PAGE);
  });

  it('opening /quotes?page=3 directly (refresh, Back, shared link) loads page 3', async () => {
    await open('/quotes?page=3');
    expectPageRequest(3).flush(SAMPLE);
    await settle();
    expect(byTestId('page')?.textContent).toContain('Page 3');
  });

  it('cancels a slower in-flight page request when the page changes (race)', async () => {
    await open();
    await loadList(FULL_PAGE);

    page.nextPage();
    await settle();
    const slowPage2 = expectPageRequest(2);

    page.previousPage(); // back before page 2 answered
    await settle();
    const page1Again = expectPageRequest(1);

    expect(slowPage2.cancelled).toBe(true);
    page1Again.flush(FULL_PAGE);
    await settle();
    expect(page.store.page()).toBe(1);
    expect(byTestId('page')?.textContent).toContain('Page 1');
  });

  it('renders the Add a quote section and reloads the current page after a quote is created', async () => {
    await open();
    await loadList();
    expect(el().querySelector('#create-quote-heading')?.textContent).toContain('Add a quote');
    expect(el().querySelector('app-create-quote-form')).not.toBeNull();
    expect(el().querySelector('app-sign-in')).toBeNull(); // signed in: no sign-in form here

    page.onQuoteCreated();
    await settle();
    expectPageRequest(1).flush([...SAMPLE, quote(4, 'New', 'Just created')]);
    await settle();
    expect(allByTestId('quote').length).toBe(4);
  });

  async function typeInto(selector: string, value: string): Promise<void> {
    const input = el().querySelector(selector) as HTMLInputElement;
    input.value = value;
    input.dispatchEvent(new Event('input'));
    await settle();
  }

  async function saveAndGet401(): Promise<void> {
    await typeInto('#quote-author', 'Seneca');
    await typeInto('#quote-text', 'Luck is preparation.');
    (byTestId('create-submit') as HTMLButtonElement).click();
    await settle();
    const post = httpMock.expectOne((r) => r.method === 'POST' && r.url === '/api/quotes');
    expect(post.request.headers.get('Authorization')).toBe('Bearer jwt-abc'); // restored session
    post.flush(null, { status: 401, statusText: 'Unauthorized' });
    await settle();
  }

  it('401 on save: sign in right here; focus goes Email -> "Add quote", values kept, list not re-fetched', async () => {
    await open();
    await loadList();
    await saveAndGet401();

    // The session is gone, so the inline sign-in form appears. No pointless
    // "Try again" (it would 401 again); a "Sign in" button instead.
    expect(el().querySelector('app-sign-in')).not.toBeNull();
    expect(byTestId('create-retry')).toBeNull();
    const goToSignIn = byTestId('create-sign-in') as HTMLButtonElement;
    goToSignIn.focus();
    goToSignIn.click();
    await settle();
    expect(document.activeElement).toBe(el().querySelector('#signin-email'));

    await typeInto('#signin-email', 'test@example.com');
    await typeInto('#signin-password', 'pw');
    (byTestId('sign-in-submit') as HTMLButtonElement).click();
    await settle();
    httpMock.expectOne('/api/auth/login').flush({ access_token: 'at', refresh_token: 'rt', expires_in: 900 });
    await settle();

    expect(el().querySelector('app-sign-in')).toBeNull(); // form gone again
    expect(byTestId('create-error')).toBeNull(); // stale alert removed
    expect(document.activeElement).toBe(byTestId('create-submit')); // back to the form
    expect((el().querySelector('#quote-author') as HTMLInputElement).value).toBe('Seneca');
    expect(router().url).toBe('/quotes'); // never left the page
    // Day-15 regression guard: the session change must not re-send the list GET.
    httpMock.expectNone((r) => r.method === 'GET' && r.url === '/api/quotes');
  });

  it('a second 401 does not pull focus into the sign-in form before "Sign in" is pressed', async () => {
    await open();
    await loadList();

    // First 401 + "Sign in" + sign in again (bumps the focus-request counter).
    await saveAndGet401();
    (byTestId('create-sign-in') as HTMLButtonElement).click();
    await settle();
    await typeInto('#signin-email', 'test@example.com');
    await typeInto('#signin-password', 'pw');
    (byTestId('sign-in-submit') as HTMLButtonElement).click();
    await settle();
    httpMock.expectOne('/api/auth/login').flush({ access_token: 'jwt-abc', refresh_token: 'rt', expires_in: 900 });
    await settle();

    // Second 401: a new sign-in form is created. Focus must stay where the
    // user is (the alert flow), not jump to Email on its own.
    await saveAndGet401();
    expect(el().querySelector('app-sign-in')).not.toBeNull();
    expect(document.activeElement).not.toBe(el().querySelector('#signin-email'));
  });

  it('logs filtered result changes from an effect', async () => {
    const log = vi.spyOn(console, 'log').mockImplementation(() => {});
    await open();
    await loadList();
    expect(log).toHaveBeenLastCalledWith('[quotes] page 1: showing 3 of 3 (search: "")');
    page.store.setSearchTerm('seneca');
    await settle();
    expect(log).toHaveBeenLastCalledWith('[quotes] page 1: showing 1 of 3 (search: "seneca")');
    log.mockRestore();
  });
});

describe('parsePage', () => {
  it.each([
    [null, 1],
    ['1', 1],
    ['2', 2],
    ['0', 1],
    ['-1', 1],
    ['abc', 1],
    ['1.5', 1],
    ['', 1],
  ])('%s -> %i', (raw, expected) => {
    expect(parsePage(raw)).toBe(expected);
  });
});
