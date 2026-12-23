import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { API_INTERCEPTORS } from './core/http/api-interceptors';
import { NO_RETRY, RETRY_CONFIG } from './core/http/retry.interceptor';
import {
  HttpTestingController,
  TestRequest,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { Observable, Subject, of } from 'rxjs';
import { App, PAGE_SIZE } from './app';
import { Quote } from './quote.model';
import { QuoteService } from './quote.service';

function quote(id: number, author: string, text: string): Quote {
  return { id, ownerId: '1', author, text, isDeleted: false, createdAt: '2026-01-01T00:00:00Z' };
}

const SAMPLE: Quote[] = [
  quote(1, 'Marcus Aurelius', 'The happiness of your life depends upon the quality of your thoughts.'),
  quote(2, 'Seneca', 'Luck is what happens when preparation meets opportunity.'),
  quote(3, 'Epictetus', 'It is not what happens to you, but how you react to it that matters.'),
];

describe('App', () => {
  let fixture: ComponentFixture<App>;
  let app: App;
  let httpMock: HttpTestingController;

  const el = () => fixture.nativeElement as HTMLElement;
  const byTestId = (id: string) => el().querySelector(`[data-testid="${id}"]`);
  const allByTestId = (id: string) => Array.from(el().querySelectorAll(`[data-testid="${id}"]`));

  function expectPageRequest(page: number): TestRequest {
    return httpMock.expectOne(
      (r) =>
        r.method === 'GET' &&
        r.url === '/api/quotes' &&
        r.params.get('page') === String(page) &&
        r.params.get('size') === String(PAGE_SIZE),
    );
  }

  beforeEach(async () => {
    TestBed.configureTestingModule({
      imports: [App],
      providers: [
        // The app's real interceptor chain; retries off here (tested in retry.interceptor.spec.ts).
        provideHttpClient(withInterceptors(API_INTERCEPTORS)),
        provideHttpClientTesting(),
        { provide: RETRY_CONFIG, useValue: NO_RETRY },
      ],
    });
    httpMock = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(App);
    app = fixture.componentInstance;
    fixture.detectChanges(); // runs the fetch effect
  });

  afterEach(() => httpMock.verify());

  it('requests GET /api/quotes?page=1&size=10 on start and shows loading meanwhile', () => {
    const req = expectPageRequest(1);
    expect(req.request.urlWithParams).toBe('/api/quotes?page=1&size=10');

    expect(app.status()).toBe('loading');
    expect(byTestId('loading')?.textContent).toContain('Loading quotes');
    req.flush([]);
  });

  it('renders quotes from a successful response', async () => {
    expectPageRequest(1).flush(SAMPLE);
    await fixture.whenStable();

    expect(app.status()).toBe('success');
    const items = allByTestId('quote');
    expect(items.length).toBe(3);
    expect(items[0].textContent).toContain('Marcus Aurelius');
    expect(items[1].textContent).toContain('Luck is what happens');
    expect(byTestId('loading')).toBeNull();
    expect(byTestId('empty')).toBeNull();
  });

  it('shows the empty state for an empty list', async () => {
    expectPageRequest(1).flush([]);
    await fixture.whenStable();

    expect(allByTestId('quote').length).toBe(0);
    expect(byTestId('empty')?.textContent).toContain('No quotes on this page.');
  });

  it('shows an error state for an HTTP error and retries on demand', async () => {
    // Shape of a real QuotesApi failure: ProblemDetails JSON (ExceptionMiddleware).
    expectPageRequest(1).flush(
      { type: 'https://tools.ietf.org/html/rfc9110#section-15.6.1', title: 'An unexpected error occurred.', status: 500 },
      { status: 500, statusText: 'Internal Server Error' },
    );
    await fixture.whenStable();

    expect(app.status()).toBe('error');
    expect(byTestId('error')?.textContent).toContain('Something went wrong on the server. Please try again later.');
    expect(byTestId('error')?.textContent).not.toContain('An unexpected error occurred.'); // body not shown

    (byTestId('error')!.querySelector('button') as HTMLButtonElement).click();
    await fixture.whenStable();

    expect(byTestId('loading')).not.toBeNull();
    expectPageRequest(1).flush(SAMPLE);
    await fixture.whenStable();
    expect(allByTestId('quote').length).toBe(3);
  });

  it('shows a connection error when the API is unreachable', async () => {
    expectPageRequest(1).error(new ProgressEvent('error'), { status: 0, statusText: '' });
    await fixture.whenStable();

    expect(byTestId('error')?.textContent).toContain('Cannot reach the Quotes API');
  });

  it('treats the dev proxy\'s empty 500 (API not running) as unreachable, not as an API error', async () => {
    // Observed live: with QuotesApi stopped, GET http://localhost:4200/api/quotes
    // returned "500 Internal Server Error", Content-Type text/plain, empty body.
    expectPageRequest(1).flush(null, {
      status: 500,
      statusText: 'Internal Server Error',
      headers: { 'Content-Type': 'text/plain' },
    });
    await fixture.whenStable();

    expect(byTestId('error')?.textContent).toContain('Cannot reach the Quotes API');
    expect(byTestId('error')?.textContent).not.toContain('returned 500');
  });

  it('shows the API\'s 400 validation response as an API error', async () => {
    expectPageRequest(1).flush(
      { title: 'One or more validation errors occurred.', status: 400, errors: { page: ['Page must be at least 1.'] } },
      { status: 400, statusText: 'Bad Request' },
    );
    await fixture.whenStable();

    expect(byTestId('error')?.textContent).toContain('Some values were not accepted by the Quotes API.');
  });

  it('recomputes filteredQuotes when searchTerm changes', async () => {
    expectPageRequest(1).flush(SAMPLE);
    await fixture.whenStable();
    expect(app.filteredQuotes().length).toBe(3);

    app.searchTerm.set('seneca'); // matches author, case-insensitive
    expect(app.filteredQuotes().map((q) => q.id)).toEqual([2]);

    app.searchTerm.set('happen'); // matches text of quotes 2 and 3
    expect(app.filteredQuotes().map((q) => q.id)).toEqual([2, 3]);

    await fixture.whenStable();
    expect(allByTestId('quote').length).toBe(2);
    expect(byTestId('summary')?.textContent).toContain('2 of 3');

    app.searchTerm.set('nothing matches this');
    await fixture.whenStable();
    expect(byTestId('empty')?.textContent).toContain('match "nothing matches this"');
  });

  it('recomputes filteredQuotes when quotes changes', async () => {
    expectPageRequest(1).flush(SAMPLE);
    await fixture.whenStable();
    app.searchTerm.set('seneca');
    expect(app.filteredQuotes().map((q) => q.id)).toEqual([2]);

    app.quotes.update((qs) => [...qs, quote(4, 'Seneca', 'We suffer more in imagination than in reality.')]);
    expect(app.filteredQuotes().map((q) => q.id)).toEqual([2, 4]);

    app.quotes.set([]);
    expect(app.filteredQuotes()).toEqual([]);
  });

  it('updates the search term from the input box', async () => {
    expectPageRequest(1).flush(SAMPLE);
    await fixture.whenStable();

    const input = el().querySelector('input[type="search"]') as HTMLInputElement;
    input.value = 'epictetus';
    input.dispatchEvent(new Event('input'));
    await fixture.whenStable();

    expect(app.searchTerm()).toBe('epictetus');
    expect(allByTestId('quote').length).toBe(1);
  });

  it('tracks list rows by quote.id (rows are reused for new objects with the same ids)', async () => {
    expectPageRequest(1).flush(SAMPLE);
    await fixture.whenStable();
    const before = allByTestId('quote');

    app.quotes.set(SAMPLE.map((q) => ({ ...q }))); // new objects, same ids
    await fixture.whenStable();
    const after = allByTestId('quote');

    expect(after.length).toBe(3);
    after.forEach((node, i) => expect(node).toBe(before[i]));
  });

  it('pages forward and back using the page query parameter', async () => {
    const fullPage = Array.from({ length: PAGE_SIZE }, (_, i) => quote(i + 1, `Author ${i + 1}`, `Text ${i + 1}`));
    expectPageRequest(1).flush(fullPage);
    await fixture.whenStable();
    expect(app.hasNextPage()).toBe(true);
    expect(app.hasPreviousPage()).toBe(false);

    app.nextPage();
    await fixture.whenStable();
    expectPageRequest(2).flush([quote(11, 'Author 11', 'Text 11')]);
    await fixture.whenStable();

    expect(byTestId('page')?.textContent).toContain('Page 2');
    expect(app.hasNextPage()).toBe(false); // short page = last page
    app.nextPage(); // ignored
    await fixture.whenStable();
    httpMock.expectNone('/api/quotes?page=3&size=10');

    app.previousPage();
    await fixture.whenStable();
    expectPageRequest(1).flush(fullPage);
  });

  it('cancels a slower in-flight page request when the page changes (race)', async () => {
    const fullPage = Array.from({ length: PAGE_SIZE }, (_, i) => quote(i + 1, `Author ${i + 1}`, `Text ${i + 1}`));
    expectPageRequest(1).flush(fullPage);
    await fixture.whenStable();

    app.nextPage(); // page 2 request goes out...
    await fixture.whenStable();
    const slowPage2 = expectPageRequest(2);

    app.previousPage(); // ...but the user goes back before it answers
    await fixture.whenStable();
    const page1Again = expectPageRequest(1);

    expect(slowPage2.cancelled).toBe(true); // stale response can never land
    page1Again.flush(fullPage);
    await fixture.whenStable();

    expect(app.page()).toBe(1);
    expect(app.quotes()[0].id).toBe(1);
    expect(byTestId('page')?.textContent).toContain('Page 1');
  });

  it('renders the Add a quote section and reloads the current page after a quote is created', async () => {
    expectPageRequest(1).flush(SAMPLE);
    await fixture.whenStable();
    expect(el().querySelector('#create-quote-heading')?.textContent).toContain('Add a quote');
    expect(el().querySelector('app-create-quote-form')).not.toBeNull();
    expect(el().querySelector('app-sign-in')).not.toBeNull();

    app.onQuoteCreated();
    await fixture.whenStable();
    expectPageRequest(1).flush([...SAMPLE, quote(4, 'New', 'Just created')]);
    await fixture.whenStable();
    expect(allByTestId('quote').length).toBe(4);
  });

  // ---------------- Focus flow across the two forms ----------------

  async function settle(): Promise<void> {
    await new Promise((resolve) => setTimeout(resolve));
    await fixture.whenStable();
  }

  async function typeInto(selector: string, value: string): Promise<void> {
    const input = el().querySelector(selector) as HTMLInputElement;
    input.value = value;
    input.dispatchEvent(new Event('input'));
    await settle();
  }

  it('401: "Sign in" moves focus to Email; after signing in focus returns to "Add quote", values kept', async () => {
    await loadList();
    await typeInto('#quote-author', 'Seneca');
    await typeInto('#quote-text', 'Luck is preparation.');
    (byTestId('create-submit') as HTMLButtonElement).click();
    await settle();
    httpMock
      .expectOne((r) => r.method === 'POST' && r.url === '/api/quotes')
      .flush(null, { status: 401, statusText: 'Unauthorized' });
    await settle();

    // 401: no pointless "Try again" (it would 401 again); a "Sign in" button instead.
    expect(byTestId('create-retry')).toBeNull();
    const goToSignIn = byTestId('create-sign-in') as HTMLButtonElement;
    expect(goToSignIn).not.toBeNull();

    goToSignIn.focus();
    goToSignIn.click();
    await settle();
    expect(document.activeElement).toBe(el().querySelector('#signin-email'));

    await typeInto('#signin-email', 'test@example.com');
    await typeInto('#signin-password', 'pw');
    (byTestId('sign-in-submit') as HTMLButtonElement).click();
    await settle();
    httpMock
      .expectOne('/api/auth/login')
      .flush({ access_token: 'at', refresh_token: 'rt', expires_in: 900 });
    await settle();

    expect(byTestId('signed-in')).not.toBeNull();
    expect(byTestId('create-error')).toBeNull(); // stale alert removed
    expect(document.activeElement).toBe(byTestId('create-submit')); // back to the form
    expect((el().querySelector('#quote-author') as HTMLInputElement).value).toBe('Seneca');
  });

  it('a normal sign-in (no 401 before it) still moves focus to "Signed in as …"', async () => {
    await loadList();
    await typeInto('#signin-email', 'test@example.com');
    await typeInto('#signin-password', 'pw');
    (byTestId('sign-in-submit') as HTMLButtonElement).click();
    await settle();
    httpMock
      .expectOne('/api/auth/login')
      .flush({ access_token: 'at', refresh_token: 'rt', expires_in: 900 });
    await settle();
    expect(document.activeElement).toBe(byTestId('signed-in'));
  });

  // Day-15 bug: the list effect subscribed through authInterceptor, whose
  // tracked accessToken() read made the effect depend on the session, so
  // signing in (or out, or a 401) silently re-sent the list GET.
  it('signing in and out does not re-send GET /api/quotes', async () => {
    await loadList();
    await typeInto('#signin-email', 'test@example.com');
    await typeInto('#signin-password', 'pw');
    (byTestId('sign-in-submit') as HTMLButtonElement).click();
    await settle();
    httpMock
      .expectOne('/api/auth/login')
      .flush({ access_token: 'at', refresh_token: 'rt', expires_in: 900 });
    await settle();
    httpMock.expectNone((r) => r.method === 'GET' && r.url === '/api/quotes');

    (byTestId('sign-out') as HTMLButtonElement).click();
    await settle();
    httpMock.expectOne('/api/auth/logout').flush({ message: 'Logged out successfully.' });
    await settle();
    httpMock.expectNone((r) => r.method === 'GET' && r.url === '/api/quotes');
    expect(allByTestId('quote').length).toBe(3);
  });

  // ---------------- Detail: GET /api/quotes/{id} ----------------

  function expectDetailRequest(id: number): TestRequest {
    return httpMock.expectOne((r) => r.method === 'GET' && r.url === `/api/quotes/${id}`);
  }

  async function loadList(quotes: Quote[] = SAMPLE): Promise<void> {
    expectPageRequest(1).flush(quotes);
    await fixture.whenStable();
  }

  async function clickQuote(index: number): Promise<void> {
    (allByTestId('quote')[index].querySelector('button') as HTMLButtonElement).click();
    await fixture.whenStable();
  }

  it('starts with an idle detail panel and sends no detail request', async () => {
    await loadList();
    expect(app.detail()).toEqual({ status: 'idle' });
    expect(byTestId('detail-idle')?.textContent).toContain('Select a quote');
    httpMock.expectNone((r) => /\/api\/quotes\/\d+$/.test(r.url));
  });

  it('does not ask the user to select a quote when the API returns an empty list', async () => {
    await loadList([]); // GET /api/quotes?page=1&size=10 -> []
    expect(byTestId('empty')?.textContent).toContain('No quotes on this page.');

    expect(byTestId('detail-idle')?.textContent).not.toContain('Select a quote');
    expect(byTestId('detail-idle')?.textContent).toContain('There are no quotes to select');
  });

  it('does not ask the user to select a quote when the search matches nothing', async () => {
    await loadList();
    app.searchTerm.set('nothing matches this');
    await fixture.whenStable();

    expect(byTestId('detail-idle')?.textContent).not.toContain('Select a quote');
    expect(byTestId('detail-idle')?.textContent).toContain('There are no quotes to select');
  });

  it('does not ask the user to select a quote while the list is loading or has failed', async () => {
    expect(byTestId('detail-idle')?.textContent).not.toContain('Select a quote'); // list still loading
    expectPageRequest(1).flush(
      { title: 'An unexpected error occurred.', status: 500 },
      { status: 500, statusText: 'Internal Server Error' },
    );
    await fixture.whenStable();
    expect(byTestId('detail-idle')?.textContent).not.toContain('Select a quote'); // list failed
  });

  it('selecting a quote requests GET /api/quotes/{id} and shows all of its fields', async () => {
    await loadList();
    await clickQuote(1); // Seneca, id 2

    const req = expectDetailRequest(2);
    expect(req.request.urlWithParams).toBe('/api/quotes/2');
    expect(byTestId('detail-loading')?.textContent).toContain('Loading quote 2');
    expect(allByTestId('quote')[1].querySelector('button')?.getAttribute('aria-pressed')).toBe('true');

    req.flush({
      id: 2, ownerId: '7', author: 'Seneca', text: 'Luck is what happens when preparation meets opportunity.',
      isDeleted: false, createdAt: '2026-12-18T08:36:49.1738419Z',
    } satisfies Quote);
    await fixture.whenStable();

    expect(byTestId('detail-text')?.textContent).toContain('Luck is what happens');
    expect(byTestId('detail-author')?.textContent).toContain('Seneca');
    expect(byTestId('detail-id')?.textContent?.trim()).toBe('2');
    expect(byTestId('detail-owner')?.textContent?.trim()).toBe('7');
    expect(byTestId('detail-created')?.textContent?.trim()).toBe('2026-12-18 08:36:49');
    expect(byTestId('detail-deleted')?.textContent?.trim()).toBe('No');
  });

  it('shows "Unknown" when createdAt is null', async () => {
    await loadList();
    await clickQuote(0);
    expectDetailRequest(1).flush({ ...SAMPLE[0], createdAt: null } satisfies Quote);
    await fixture.whenStable();

    expect(byTestId('detail-created')?.textContent?.trim()).toBe('Unknown');
  });

  it('shows a not-found state for 404 (QuotesApi sends no body) and leaves the list alone', async () => {
    await loadList();
    await clickQuote(0);
    expectDetailRequest(1).flush(null, { status: 404, statusText: 'Not Found' });
    await fixture.whenStable();

    expect(app.detail()).toEqual({ status: 'not-found', id: 1 });
    expect(byTestId('detail-not-found')?.textContent).toContain('Quote 1 was not found');
    expect(app.status()).toBe('success');
    expect(allByTestId('quote').length).toBe(3);
    expect(byTestId('error')).toBeNull();
  });

  it('shows a detail error for 500 and retries the same id', async () => {
    await loadList();
    await clickQuote(2);
    expectDetailRequest(3).flush(
      { title: 'An unexpected error occurred.', status: 500 },
      { status: 500, statusText: 'Internal Server Error' },
    );
    await fixture.whenStable();

    expect(byTestId('detail-error')?.textContent).toContain('Something went wrong on the server.');
    expect(app.status()).toBe('success'); // list unaffected

    (byTestId('detail-error')!.querySelector('button') as HTMLButtonElement).click();
    await fixture.whenStable();
    expect(byTestId('detail-loading')).not.toBeNull();
    expectDetailRequest(3).flush(SAMPLE[2]);
    await fixture.whenStable();
    expect(byTestId('detail-author')?.textContent).toContain('Epictetus');
  });

  it('keeps the list rendered while the detail is loading', async () => {
    await loadList();
    await clickQuote(0);
    const req = expectDetailRequest(1);

    expect(app.detail().status).toBe('loading');
    expect(app.status()).toBe('success');
    expect(allByTestId('quote').length).toBe(3);
    expect(byTestId('loading')).toBeNull();
    req.flush(SAMPLE[0]);
  });

  it('keeps the detail rendered while the list loads, and through a list error', async () => {
    const fullPage = Array.from({ length: PAGE_SIZE }, (_, i) => quote(i + 1, `Author ${i + 1}`, `Text ${i + 1}`));
    await loadList(fullPage);
    await clickQuote(0);
    expectDetailRequest(1).flush(fullPage[0]);
    await fixture.whenStable();

    app.nextPage();
    await fixture.whenStable();
    const page2 = expectPageRequest(2);
    expect(byTestId('loading')).not.toBeNull(); // list loading...
    expect(byTestId('detail-author')?.textContent).toContain('Author 1'); // ...detail still shown

    page2.flush({ title: 'An unexpected error occurred.', status: 500 }, { status: 500, statusText: 'Internal Server Error' });
    await fixture.whenStable();
    expect(byTestId('error')).not.toBeNull(); // list error...
    expect(app.detail().status).toBe('success'); // ...detail untouched
    expect(byTestId('detail-author')?.textContent).toContain('Author 1');
  });

  it('keeps the selected detail when searching hides its row', async () => {
    await loadList();
    await clickQuote(1);
    expectDetailRequest(2).flush(SAMPLE[1]);
    await fixture.whenStable();

    app.searchTerm.set('epictetus');
    await fixture.whenStable();
    expect(allByTestId('quote').length).toBe(1);
    expect(byTestId('detail-author')?.textContent).toContain('Seneca');
  });

  it('race (HTTP): selecting B while A is in flight cancels A and shows B', async () => {
    await loadList();
    await clickQuote(0); // A = id 1
    const reqA = expectDetailRequest(1);
    await clickQuote(1); // B = id 2
    const reqB = expectDetailRequest(2);

    expect(reqA.cancelled).toBe(true);
    reqB.flush(SAMPLE[1]);
    await fixture.whenStable();

    expect(app.selectedId()).toBe(2);
    expect(byTestId('detail-author')?.textContent).toContain('Seneca');
  });

  it('logs filtered result changes from an effect', async () => {
    const log = vi.spyOn(console, 'log').mockImplementation(() => {});
    expectPageRequest(1).flush(SAMPLE);
    await fixture.whenStable();
    expect(log).toHaveBeenLastCalledWith('[quotes] page 1: showing 3 of 3 (search: "")');

    app.searchTerm.set('seneca');
    await fixture.whenStable();
    expect(log).toHaveBeenLastCalledWith('[quotes] page 1: showing 1 of 3 (search: "seneca")');
    log.mockRestore();
  });
});

// Controlled responses: each detail request is a Subject the test resolves by
// hand, so responses can arrive in any order (HttpTestingController cannot
// deliver a response for a request that was already cancelled).
describe('App detail race with controlled responses', () => {
  let fixture: ComponentFixture<App>;
  let app: App;
  let pending: Map<number, Subject<Quote>>;

  const detailText = (testId: string) =>
    (fixture.nativeElement as HTMLElement).querySelector(`[data-testid="${testId}"]`)?.textContent ?? '';

  beforeEach(async () => {
    pending = new Map<number, Subject<Quote>>();
    const stub: Pick<QuoteService, 'getQuotes' | 'getQuoteById'> = {
      getQuotes: (): Observable<Quote[]> => of(SAMPLE),
      getQuoteById: (id: number): Observable<Quote> => {
        const response = new Subject<Quote>();
        pending.set(id, response);
        return response;
      },
    };
    TestBed.configureTestingModule({
      imports: [App],
      providers: [{ provide: QuoteService, useValue: stub }],
    });
    fixture = TestBed.createComponent(App);
    app = fixture.componentInstance;
    await fixture.whenStable();
  });

  function respond(id: number): void {
    const response = pending.get(id)!;
    response.next(SAMPLE.find((q) => q.id === id)!);
    response.complete();
  }

  it('B responds first, A responds afterwards: the UI keeps showing B', async () => {
    app.selectQuote(1); // A
    app.selectQuote(2); // B, before A answered
    await fixture.whenStable();
    expect(detailText('detail-loading')).toContain('Loading quote 2');

    respond(2); // B first
    await fixture.whenStable();
    expect(detailText('detail-author')).toContain('Seneca');

    respond(1); // A afterwards: must be ignored
    await fixture.whenStable();
    expect(app.detail()).toEqual({ status: 'success', quote: SAMPLE[1] });
    expect(detailText('detail-author')).toContain('Seneca');
    expect(detailText('detail-author')).not.toContain('Marcus Aurelius');
  });

  it('a late error for A cannot replace a successful B', async () => {
    app.selectQuote(1);
    app.selectQuote(2);
    respond(2);
    pending.get(1)!.error(new Error('late failure for A'));
    await fixture.whenStable();

    expect(app.detail().status).toBe('success');
    expect(detailText('detail-author')).toContain('Seneca');
  });

  it('A responds while still the latest selection: A is shown (no over-cancelling)', async () => {
    app.selectQuote(1);
    respond(1);
    await fixture.whenStable();
    expect(detailText('detail-author')).toContain('Marcus Aurelius');
  });
});
