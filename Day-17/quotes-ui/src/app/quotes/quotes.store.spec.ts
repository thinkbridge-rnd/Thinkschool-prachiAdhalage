import { TestBed } from '@angular/core/testing';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import {
  HttpTestingController,
  TestRequest,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { Observable, Subject } from 'rxjs';
import { API_INTERCEPTORS } from '../core/http/api-interceptors';
import { NO_RETRY, RETRY_CONFIG } from '../core/http/retry.interceptor';
import { Quote } from '../quote.model';
import { QuoteService } from '../quote.service';
import { PAGE_SIZE, QuotesStore } from './quotes.store';

function quote(id: number, author: string, text: string): Quote {
  return { id, ownerId: '1', author, text, isDeleted: false, createdAt: '2026-12-23T10:48:22.0564598Z' };
}

const SAMPLE: Quote[] = [
  quote(1, 'Ada Lovelace', 'That brain of mine is something more than merely mortal.'),
  quote(2, 'Seneca', 'Luck is what happens when preparation meets opportunity.'),
  quote(3, 'Epictetus', 'It is not what happens to you, but how you react to it that matters.'),
];

const FULL_PAGE = Array.from({ length: PAGE_SIZE }, (_, i) => quote(i + 1, `A${i + 1}`, `T${i + 1}`));

// The store with the real QuoteService and the app's interceptor chain
// (retries off; retry is tested in retry.interceptor.spec.ts). Only the
// network is faked.
describe('QuotesStore', () => {
  let store: QuotesStore;
  let httpMock: HttpTestingController;

  const listRequests = () =>
    httpMock.match((r) => r.method === 'GET' && r.url === '/api/quotes');

  function expectPage(page: number): TestRequest {
    return httpMock.expectOne(
      (r) =>
        r.method === 'GET' &&
        r.url === '/api/quotes' &&
        r.params.get('page') === String(page) &&
        r.params.get('size') === String(PAGE_SIZE),
    );
  }

  function expectQuote(id: number): TestRequest {
    return httpMock.expectOne((r) => r.method === 'GET' && r.url === `/api/quotes/${id}`);
  }

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors(API_INTERCEPTORS)),
        provideHttpClientTesting(),
        { provide: RETRY_CONFIG, useValue: NO_RETRY },
      ],
    });
    store = TestBed.inject(QuotesStore);
    httpMock = TestBed.inject(HttpTestingController);
  });

  // finally: if a test fails with a request still open, verify() throws;
  // resetting anyway keeps that one failure from breaking every later test.
  afterEach(() => {
    try {
      httpMock.verify();
    } finally {
      TestBed.resetTestingModule();
    }
  });

  // ---------------- List ----------------

  it('starts idle: counts as loading, not empty, nothing selected, no request', () => {
    expect(store.status()).toBe('idle');
    expect(store.loading()).toBe(true);
    expect(store.empty()).toBe(false);
    expect(store.quotes()).toEqual([]);
    expect(store.selected()).toEqual({ status: 'none' });
    httpMock.expectNone(() => true);
  });

  it('loadPage(1): GET /api/quotes?page=1&size=10, loading, then the quotes', () => {
    store.loadPage(1);
    expect(store.status()).toBe('loading');
    expect(store.loading()).toBe(true);
    const req = expectPage(1);
    expect(req.request.urlWithParams).toBe('/api/quotes?page=1&size=10');

    req.flush(SAMPLE);
    expect(store.status()).toBe('success');
    expect(store.loading()).toBe(false);
    expect(store.quotes()).toEqual(SAMPLE);
    expect(store.empty()).toBe(false);
    expect(store.error()).toBeNull();
  });

  it('an empty array is "empty"; loading and error are not', () => {
    store.loadPage(1);
    expect(store.empty()).toBe(false); // loading
    expectPage(1).flush([]);
    expect(store.empty()).toBe(true);

    store.reload();
    expectPage(1).flush(null, { status: 503, statusText: 'Service Unavailable' });
    expect(store.status()).toBe('error');
    expect(store.empty()).toBe(false); // an error is not "no quotes"
  });

  it('an API error sets the friendly ApiError message, never the response body', () => {
    store.loadPage(1);
    expectPage(1).flush(
      { title: 'An unexpected error occurred.', status: 500, detail: 'Please try again later.' },
      { status: 500, statusText: 'Internal Server Error' },
    );
    expect(store.status()).toBe('error');
    expect(store.error()).toBe('Something went wrong on the server. Please try again later.');
    expect(store.quotes()).toEqual([]);
  });

  it('a network error gives the "cannot reach" message; reload() then recovers and clears the error', () => {
    store.loadPage(1);
    expectPage(1).error(new ProgressEvent('error'), { status: 0, statusText: '' });
    expect(store.error()).toContain('Cannot reach the Quotes API');

    store.reload();
    expect(store.error()).toBeNull();
    expect(store.status()).toBe('loading');
    expectPage(1).flush(SAMPLE);
    expect(store.status()).toBe('success');
  });

  it('repeated loadPage for the page that is loading sends one request', () => {
    store.loadPage(1);
    store.loadPage(1);
    store.loadPage(1);
    expect(listRequests().length).toBe(1);
  });

  it('loadPage for the page already on screen keeps it (no "Loading…") and checks it with one background request', () => {
    store.loadPage(1);
    expectPage(1).flush(SAMPLE);

    store.loadPage(1); // back to the list
    store.loadPage(1); // and again before the check answers: still one request
    expect(store.status()).toBe('success');
    expect(store.loading()).toBe(false);
    expect(store.quotes()).toEqual(SAMPLE);
    const check = expectPage(1);

    // Someone else created a quote meanwhile: the check brings it in.
    check.flush([...SAMPLE, quote(4, 'New', 'Created in another tab')]);
    expect(store.quotes().length).toBe(4);
  });

  it('a failed background check of the list keeps the list on screen, with no error', () => {
    store.loadPage(1);
    expectPage(1).flush(SAMPLE);
    store.loadPage(1);
    expectPage(1).flush(null, { status: 503, statusText: 'Service Unavailable' });
    expect(store.status()).toBe('success');
    expect(store.error()).toBeNull();
    expect(store.quotes()).toEqual(SAMPLE);
  });

  it('reload() shows "Loading…" and asks again', () => {
    store.loadPage(1);
    expectPage(1).flush(SAMPLE);
    store.reload();
    expect(store.status()).toBe('loading');
    expectPage(1).flush([...SAMPLE, quote(4, 'New', 'Just created')]);
    expect(store.quotes().length).toBe(4);
  });

  it('after an error, loadPage for the same page asks again (an error is not cached)', () => {
    store.loadPage(1);
    expectPage(1).flush(null, { status: 503, statusText: 'Service Unavailable' });
    store.loadPage(1);
    expectPage(1).flush(SAMPLE);
    expect(store.status()).toBe('success');
  });

  it('outdated response: page 2 is cancelled when page 1 is asked for before it answers', () => {
    store.loadPage(1);
    expectPage(1).flush(FULL_PAGE);
    store.loadPage(2);
    const slowPage2 = expectPage(2);
    store.loadPage(1);
    const page1 = expectPage(1);

    expect(slowPage2.cancelled).toBe(true);
    page1.flush(FULL_PAGE);
    expect(store.page()).toBe(1);
    expect(store.quotes()[0].id).toBe(1);
  });

  it('quoteCreated() reloads the current page', () => {
    store.loadPage(2);
    expectPage(2).flush(SAMPLE);
    store.quoteCreated();
    expectPage(2).flush(SAMPLE);
    expect(store.page()).toBe(2);
  });

  it('hasNextPage only for a full page that loaded; hasPreviousPage after page 1', () => {
    store.loadPage(1);
    expect(store.hasNextPage()).toBe(false); // still loading
    expectPage(1).flush(FULL_PAGE);
    expect(store.hasNextPage()).toBe(true);
    expect(store.hasPreviousPage()).toBe(false);

    store.loadPage(2);
    // Page 1's full list is still in memory while page 2 loads: Next must
    // still be off, or a second click would skip to page 3.
    expect(store.hasNextPage()).toBe(false);
    expect(store.hasPreviousPage()).toBe(true);
    expectPage(2).flush([quote(11, 'A11', 'T11')]);
    expect(store.hasNextPage()).toBe(false); // short page = last page
  });

  it('filteredQuotes follows both the search term and the quotes', () => {
    store.loadPage(1);
    expectPage(1).flush(SAMPLE);
    store.setSearchTerm('  SENECA ');
    expect(store.filteredQuotes().map((q) => q.id)).toEqual([2]);
    store.setSearchTerm('happen');
    expect(store.filteredQuotes().map((q) => q.id)).toEqual([2, 3]);

    store.reload();
    expectPage(1).flush([...SAMPLE, quote(4, 'Seneca', 'We suffer more in imagination.')]);
    store.setSearchTerm('seneca');
    expect(store.filteredQuotes().map((q) => q.id)).toEqual([2, 4]);
  });

  // ---------------- Selected quote ----------------

  it('selectQuote(id): GET /api/quotes/{id}, loading, then the quote', () => {
    store.selectQuote(2);
    expect(store.selected()).toEqual({ status: 'loading', id: 2 });
    expect(store.selectedQuote()).toBeNull();
    expectQuote(2).flush(SAMPLE[1]);
    expect(store.selected()).toEqual({ status: 'success', quote: SAMPLE[1] });
    expect(store.selectedQuote()).toEqual(SAMPLE[1]);
  });

  it('404 (QuotesApi sends no body) is "not-found"; retrySelected asks again', () => {
    store.selectQuote(99999);
    expectQuote(99999).flush(null, { status: 404, statusText: 'Not Found' });
    expect(store.selected()).toEqual({ status: 'not-found', id: 99999 });
    store.retrySelected();
    expectQuote(99999).flush(null, { status: 404, statusText: 'Not Found' });
  });

  it('500 is "error" with the friendly message; retrySelected recovers', () => {
    store.selectQuote(3);
    expectQuote(3).flush({ title: 'An unexpected error occurred.', status: 500 }, { status: 500, statusText: 'Internal Server Error' });
    expect(store.selected()).toEqual({
      status: 'error',
      id: 3,
      message: 'Something went wrong on the server. Please try again later.',
    });
    store.retrySelected();
    expect(store.selected()).toEqual({ status: 'loading', id: 3 });
    expectQuote(3).flush(SAMPLE[2]);
    expect(store.selectedQuote()?.author).toBe('Epictetus');
  });

  it('retrySelected does nothing while loading, after success, or with nothing selected', () => {
    store.retrySelected();
    store.selectQuote(1);
    store.retrySelected();
    expectQuote(1).flush(SAMPLE[0]);
    store.retrySelected();
    httpMock.expectNone((r) => r.url.startsWith('/api/quotes/'));
  });

  it('repeated selectQuote for the id that is loading sends one request', () => {
    store.selectQuote(1);
    store.selectQuote(1);
    store.selectQuote(1);
    expectQuote(1).flush(SAMPLE[0]);
  });

  it('selecting the quote already on screen keeps it (no "Loading…") and checks it with one background request', () => {
    store.selectQuote(1);
    expectQuote(1).flush(SAMPLE[0]);

    store.selectQuote(1); // e.g. back to /quotes/1 again
    store.selectQuote(1);
    expect(store.selected()).toEqual({ status: 'success', quote: SAMPLE[0] });
    const edited = { ...SAMPLE[0], text: 'Changed on the server' };
    expectQuote(1).flush(edited);
    expect(store.selectedQuote()).toEqual(edited);
  });

  it('a failed background check (500) keeps the quote on screen; it is not replaced by an error', () => {
    store.selectQuote(1);
    expectQuote(1).flush(SAMPLE[0]);
    store.selectQuote(1);
    expectQuote(1).flush(null, { status: 500, statusText: 'Internal Server Error' });
    expect(store.selected()).toEqual({ status: 'success', quote: SAMPLE[0] });
  });

  it('a background check for quote 1 is cancelled when quote 2 is selected', () => {
    store.selectQuote(1);
    expectQuote(1).flush(SAMPLE[0]);
    store.selectQuote(1);
    const check = expectQuote(1);
    store.selectQuote(2);
    expect(check.cancelled).toBe(true);
    expect(store.selected()).toEqual({ status: 'loading', id: 2 });
    expectQuote(2).flush(SAMPLE[1]);
  });

  // The bug fixed in piece 2 (see DAY16-PIECE2-SUBMISSION.md): before the
  // fix, the second selectQuote(3) sent nothing and quote 3 kept showing.
  it('a quote soft-deleted elsewhere (DELETE /api/quotes/{id}) shows "not found" on the next visit', () => {
    store.selectQuote(3);
    expectQuote(3).flush(SAMPLE[2]);
    // Meanwhile the owner deletes quote 3 in another tab; the API now answers 404.
    store.selectQuote(3); // the user opens /quotes/3 again
    expectQuote(3).flush(null, { status: 404, statusText: 'Not Found' });
    expect(store.selected()).toEqual({ status: 'not-found', id: 3 });
  });

  it('outdated response: selecting 2 while 1 is in flight cancels the request for 1', () => {
    store.selectQuote(1);
    const req1 = expectQuote(1);
    store.selectQuote(2);
    const req2 = expectQuote(2);
    expect(req1.cancelled).toBe(true);
    req2.flush(SAMPLE[1]);
    expect(store.selectedQuote()?.id).toBe(2);
  });

  it('selectInvalid cancels a pending request, sends none, and shows the raw value', () => {
    store.selectQuote(1);
    const req1 = expectQuote(1);
    store.selectInvalid('abc');
    expect(req1.cancelled).toBe(true);
    expect(store.selected()).toEqual({ status: 'invalid', raw: 'abc' });
    httpMock.expectNone(() => true);
  });

  it('list and selected quote are independent: a list error leaves the quote, and the other way round', () => {
    store.loadPage(1);
    expectPage(1).flush(SAMPLE);
    store.selectQuote(2);
    expectQuote(2).flush(null, { status: 404, statusText: 'Not Found' });
    expect(store.status()).toBe('success');

    store.selectQuote(1);
    expectQuote(1).flush(SAMPLE[0]);
    store.reload();
    expectPage(1).flush(null, { status: 503, statusText: 'Service Unavailable' });
    expect(store.selectedQuote()?.id).toBe(1);
  });
});

// Responses answered by hand in any order (HttpTestingController cannot
// answer a request that was already cancelled).
describe('QuotesStore with responses in any order', () => {
  let store: QuotesStore;
  let pages: Map<number, Subject<Quote[]>>;
  let quotes: Map<number, Subject<Quote>>;

  beforeEach(() => {
    pages = new Map();
    quotes = new Map();
    const stub: Pick<QuoteService, 'getQuotes' | 'getQuoteById'> = {
      getQuotes: (page: number): Observable<Quote[]> => {
        const s = new Subject<Quote[]>();
        pages.set(page, s);
        return s;
      },
      getQuoteById: (id: number): Observable<Quote> => {
        const s = new Subject<Quote>();
        quotes.set(id, s);
        return s;
      },
    };
    TestBed.configureTestingModule({ providers: [{ provide: QuoteService, useValue: stub }] });
    store = TestBed.inject(QuotesStore);
  });

  it('page 1 answers after page 2 was asked for: page 2 stays on screen', () => {
    store.loadPage(1);
    store.loadPage(2);
    pages.get(2)!.next([quote(11, 'Page two', '…')]);
    pages.get(1)!.next(SAMPLE); // late answer for the old page
    expect(store.page()).toBe(2);
    expect(store.quotes().map((q) => q.id)).toEqual([11]);
  });

  it('a late error for the old page cannot replace the new page', () => {
    store.loadPage(1);
    store.loadPage(2);
    pages.get(2)!.next(SAMPLE);
    pages.get(1)!.error(new Error('late failure for page 1'));
    expect(store.status()).toBe('success');
    expect(store.error()).toBeNull();
  });

  it('quote 1 answers after quote 2 was selected: quote 2 stays', () => {
    store.selectQuote(1);
    store.selectQuote(2);
    quotes.get(2)!.next(SAMPLE[1]);
    quotes.get(1)!.next(SAMPLE[0]);
    expect(store.selectedQuote()?.id).toBe(2);
  });

  it('a late answer after selectInvalid cannot bring the old quote back', () => {
    store.selectQuote(1);
    store.selectInvalid('abc');
    quotes.get(1)!.next(SAMPLE[0]);
    expect(store.selected()).toEqual({ status: 'invalid', raw: 'abc' });
  });
});
