import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import {
  HttpTestingController,
  TestRequest,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { App, PAGE_SIZE } from './app';
import { Quote } from './quote.model';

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
      providers: [provideHttpClient(), provideHttpClientTesting()],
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
    expect(byTestId('error')?.textContent).toContain('500 Internal Server Error');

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

    expect(byTestId('error')?.textContent).toContain('returned 400 Bad Request');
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
