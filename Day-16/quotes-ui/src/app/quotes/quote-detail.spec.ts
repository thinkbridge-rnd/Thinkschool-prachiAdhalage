import { TestBed } from '@angular/core/testing';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import {
  HttpTestingController,
  TestRequest,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Observable, Subject } from 'rxjs';
import { API_INTERCEPTORS } from '../core/http/api-interceptors';
import { NO_RETRY, RETRY_CONFIG } from '../core/http/retry.interceptor';
import { Quote } from '../quote.model';
import { QuoteService } from '../quote.service';
import { QuoteDetail } from './quote-detail';
import { MAX_QUOTE_ID, parseQuoteId } from './quote-id';

function quote(id: number, author: string, text: string): Quote {
  return { id, ownerId: '1', author, text, isDeleted: false, createdAt: '2026-01-01T00:00:00Z' };
}

const SAMPLE: Quote[] = [
  quote(1, 'Marcus Aurelius', 'The happiness of your life depends upon the quality of your thoughts.'),
  quote(2, 'Seneca', 'Luck is what happens when preparation meets opportunity.'),
  quote(3, 'Epictetus', 'It is not what happens to you, but how you react to it that matters.'),
];

describe('QuoteDetail (/quotes/:id)', () => {
  let harness: RouterTestingHarness;
  let httpMock: HttpTestingController;

  const el = () => harness.fixture.nativeElement as HTMLElement;
  const byTestId = (id: string) => el().querySelector(`[data-testid="${id}"]`);
  const text = (id: string) => byTestId(id)?.textContent?.trim() ?? '';

  // Any request whose URL starts with /api/quotes/ (a detail request).
  const isDetailRequest = (r: { url: string }) => r.url.startsWith('/api/quotes/');

  function expectDetailRequest(id: number): TestRequest {
    return httpMock.expectOne((r) => r.method === 'GET' && r.url === `/api/quotes/${id}`);
  }

  async function settle(): Promise<void> {
    await new Promise((resolve) => setTimeout(resolve));
    await harness.fixture.whenStable();
  }

  async function navigate(url: string): Promise<void> {
    await harness.navigateByUrl(url);
    harness.detectChanges();
  }

  beforeEach(async () => {
    TestBed.configureTestingModule({
      providers: [
        provideRouter([
          { path: 'quotes', children: [] },
          { path: 'quotes/:id', component: QuoteDetail },
        ]),
        provideHttpClient(withInterceptors(API_INTERCEPTORS)),
        provideHttpClientTesting(),
        { provide: RETRY_CONFIG, useValue: NO_RETRY },
      ],
    });
    httpMock = TestBed.inject(HttpTestingController);
    harness = await RouterTestingHarness.create();
  });

  afterEach(() => httpMock.verify());

  it('reads :id from the route and requests GET /api/quotes/{id} with that number', async () => {
    await navigate('/quotes/2');

    const req = expectDetailRequest(2);
    expect(req.request.urlWithParams).toBe('/api/quotes/2');
    expect(text('detail-loading')).toContain('Loading quote 2');

    req.flush({
      id: 2, ownerId: '7', author: 'Seneca', text: 'Luck is what happens when preparation meets opportunity.',
      isDeleted: false, createdAt: '2026-12-18T08:36:49.1738419Z',
    } satisfies Quote);
    await settle();

    expect(text('detail-text')).toContain('Luck is what happens');
    expect(text('detail-author')).toContain('Seneca');
    expect(text('detail-id')).toBe('2');
    expect(text('detail-owner')).toBe('7');
    expect(text('detail-created')).toBe('2026-12-18 08:36:49');
    expect(text('detail-deleted')).toBe('No');
  });

  it('shows "Unknown" when createdAt is null', async () => {
    await navigate('/quotes/1');
    expectDetailRequest(1).flush({ ...SAMPLE[0], createdAt: null } satisfies Quote);
    await settle();
    expect(text('detail-created')).toBe('Unknown');
  });

  it.each(['abc', '0', '-1', '1.5', '1e3', '05', '%20', String(MAX_QUOTE_ID + 1)])(
    '/quotes/%s is not a valid id: message shown, no API request sent',
    async (raw) => {
      await navigate(`/quotes/${raw}`);
      await settle();

      httpMock.expectNone(isDetailRequest);
      expect(byTestId('detail-invalid')?.getAttribute('role')).toBe('alert');
      expect(text('detail-invalid')).toContain('is not a valid quote id');
      expect(byTestId('detail-loading')).toBeNull();
    },
  );

  it('a nonexistent quote (/quotes/99999, 404 with no body) shows "not found"', async () => {
    await navigate('/quotes/99999');
    expectDetailRequest(99999).flush(null, { status: 404, statusText: 'Not Found' });
    await settle();

    expect(byTestId('detail-not-found')?.getAttribute('role')).toBe('alert');
    expect(text('detail-not-found')).toBe('Quote 99999 was not found. It may have been deleted.');
    expect(byTestId('detail-retry')).toBeNull(); // asking again would give the same 404
  });

  it('a 500 shows the friendly error (not the body) and Retry asks for the same id', async () => {
    await navigate('/quotes/3');
    expectDetailRequest(3).flush(
      { title: 'An unexpected error occurred.', status: 500 },
      { status: 500, statusText: 'Internal Server Error' },
    );
    await settle();

    expect(text('detail-error')).toContain('Something went wrong on the server.');
    expect(text('detail-error')).not.toContain('An unexpected error occurred.');

    (byTestId('detail-retry') as HTMLButtonElement).click();
    await settle();
    expect(byTestId('detail-loading')).not.toBeNull();
    expectDetailRequest(3).flush(SAMPLE[2]);
    await settle();
    expect(text('detail-author')).toContain('Epictetus');
  });

  it('API unreachable: shows the network message', async () => {
    await navigate('/quotes/3');
    expectDetailRequest(3).error(new ProgressEvent('error'), { status: 0, statusText: '' });
    await settle();
    expect(text('detail-error')).toContain('Cannot reach the Quotes API');
  });

  it('changing :id on the same (reused) component loads the new quote', async () => {
    await navigate('/quotes/1');
    const first = harness.routeDebugElement?.componentInstance;
    expectDetailRequest(1).flush(SAMPLE[0]);
    await settle();
    expect(text('detail-author')).toContain('Marcus Aurelius');

    await navigate('/quotes/2');
    expect(harness.routeDebugElement?.componentInstance).toBe(first); // reused, not re-created
    expect(text('detail-loading')).toContain('Loading quote 2');
    expectDetailRequest(2).flush(SAMPLE[1]);
    await settle();
    expect(text('detail-author')).toContain('Seneca');
  });

  it('race (HTTP): going to /quotes/2 while /quotes/1 is in flight cancels the request for 1', async () => {
    await navigate('/quotes/1');
    const reqA = expectDetailRequest(1);
    await navigate('/quotes/2');
    const reqB = expectDetailRequest(2);

    expect(reqA.cancelled).toBe(true);
    reqB.flush(SAMPLE[1]);
    await settle();
    expect(text('detail-author')).toContain('Seneca');
  });

  it('going from a valid id to an invalid one cancels the pending request and sends none', async () => {
    await navigate('/quotes/1');
    const reqA = expectDetailRequest(1);
    await navigate('/quotes/abc');
    await settle();

    expect(reqA.cancelled).toBe(true);
    httpMock.expectNone(isDetailRequest);
    expect(byTestId('detail-invalid')).not.toBeNull();
  });

  it('has a link back to /quotes', async () => {
    await navigate('/quotes/1');
    expectDetailRequest(1).flush(SAMPLE[0]);
    await settle();

    (byTestId('back-to-quotes') as HTMLAnchorElement).click();
    await settle();
    expect(TestBed.inject(Router).url).toBe('/quotes');
  });
});

// Controlled responses: each request is a Subject the test answers by hand,
// so responses can arrive in any order (HttpTestingController cannot deliver
// a response to a request that was already cancelled).
describe('QuoteDetail route race with controlled responses', () => {
  let harness: RouterTestingHarness;
  let pending: Map<number, Subject<Quote>>;

  const text = (id: string) =>
    (harness.fixture.nativeElement as HTMLElement).querySelector(`[data-testid="${id}"]`)?.textContent ?? '';

  beforeEach(async () => {
    pending = new Map<number, Subject<Quote>>();
    const stub: Pick<QuoteService, 'getQuoteById'> = {
      getQuoteById: (id: number): Observable<Quote> => {
        const response = new Subject<Quote>();
        pending.set(id, response);
        return response;
      },
    };
    TestBed.configureTestingModule({
      providers: [
        provideRouter([{ path: 'quotes/:id', component: QuoteDetail }]),
        { provide: QuoteService, useValue: stub },
      ],
    });
    harness = await RouterTestingHarness.create();
  });

  function respond(id: number): void {
    const response = pending.get(id)!;
    response.next(SAMPLE.find((q) => q.id === id)!);
    response.complete();
  }

  it('/quotes/2 answers first, /quotes/1 answers afterwards: the page keeps showing 2', async () => {
    await harness.navigateByUrl('/quotes/1');
    await harness.navigateByUrl('/quotes/2'); // before 1 answered
    respond(2);
    await harness.fixture.whenStable();
    expect(text('detail-author')).toContain('Seneca');

    respond(1); // late answer for the old id: must be ignored
    await harness.fixture.whenStable();
    expect(text('detail-author')).toContain('Seneca');
    expect(text('detail-author')).not.toContain('Marcus Aurelius');
  });

  it('a late error for the old id cannot replace the current quote', async () => {
    await harness.navigateByUrl('/quotes/1');
    await harness.navigateByUrl('/quotes/2');
    respond(2);
    pending.get(1)!.error(new Error('late failure for 1'));
    await harness.fixture.whenStable();
    expect(text('detail-author')).toContain('Seneca');
    expect(text('detail-error')).toBe('');
  });
});

describe('parseQuoteId', () => {
  it.each([
    ['1', 1],
    ['42', 42],
    [String(MAX_QUOTE_ID), MAX_QUOTE_ID],
  ])('%s -> %i', (raw, expected) => {
    expect(parseQuoteId(raw)).toBe(expected);
  });

  it.each([null, '', 'abc', '0', '-1', '1.5', '1e3', ' 5', '05', '0x10', String(MAX_QUOTE_ID + 1), '99999999999'])(
    '%s -> null',
    (raw) => {
      expect(parseQuoteId(raw)).toBeNull();
    },
  );
});
