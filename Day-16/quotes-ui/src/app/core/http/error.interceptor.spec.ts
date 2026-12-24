import { TestBed } from '@angular/core/testing';
import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { firstValueFrom } from 'rxjs';
import { API_ERROR_MESSAGES, ApiError } from './api-error';
import { API_INTERCEPTORS } from './api-interceptors';
import { NO_RETRY, RETRY_CONFIG } from './retry.interceptor';

// Response bodies below are the real QuotesApi bodies recorded in
// Day-15/CHARACTERIZATION-TEST-RESULTS.md, except the 500 body, which is
// ExceptionMiddleware's shape read from the backend code.
const BLANK_FIELDS_400 = {
  type: 'https://tools.ietf.org/html/rfc9110#section-15.5.1',
  title: 'One or more validation errors occurred.',
  status: 400,
  errors: { author: ['Author is required.'], text: ['Quote text is required.'] },
  traceId: '00-2fa071d760550679441cfee3652ad3ab-c098442b7d4023ca-03',
};

describe('errorInterceptor (ApiError mapping)', () => {
  let http: HttpClient;
  let httpMock: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors(API_INTERCEPTORS)),
        provideHttpClientTesting(),
        { provide: RETRY_CONFIG, useValue: NO_RETRY },
      ],
    });
    http = TestBed.inject(HttpClient);
    httpMock = TestBed.inject(HttpTestingController);
  });

  afterEach(() => httpMock.verify());

  // Sends one request, answers it with `respond`, returns what the caller got.
  async function failWith(
    respond: (req: ReturnType<HttpTestingController['expectOne']>) => void,
    method: 'GET' | 'POST' = 'POST',
  ): Promise<ApiError> {
    const result = firstValueFrom(
      method === 'GET' ? http.get('/api/quotes') : http.post('/api/quotes', {}),
    ).then(
      () => {
        throw new Error('expected an error');
      },
      (error: unknown) => error,
    );
    respond(httpMock.expectOne('/api/quotes'));
    const error = await result;
    expect(error).toBeInstanceOf(ApiError);
    return error as ApiError;
  }

  it('400 ValidationProblemDetails -> "validation" with every field message kept as sent', async () => {
    const error = await failWith((req) =>
      req.flush(BLANK_FIELDS_400, { status: 400, statusText: 'Bad Request' }),
    );

    expect(error.kind).toBe('validation');
    expect(error.status).toBe(400);
    expect(error.fieldErrors).toEqual({
      author: ['Author is required.'],
      text: ['Quote text is required.'],
    });
    expect(error.hasFieldErrors).toBe(true);
    expect(error.message).toBe(API_ERROR_MESSAGES.validation);
    expect(error.problem?.title).toBe('One or more validation errors occurred.');
    expect(error.problem?.traceId).toBe(BLANK_FIELDS_400.traceId);
  });

  it('400 from Quote.Create (one field, length rule) keeps that key and message', async () => {
    const error = await failWith((req) =>
      req.flush(
        { ...BLANK_FIELDS_400, errors: { author: ['Author must be between 1 and 200 characters.'] } },
        { status: 400, statusText: 'Bad Request' },
      ),
    );
    expect(error.fieldErrors).toEqual({ author: ['Author must be between 1 and 200 characters.'] });
  });

  it('400 ProblemDetails without errors -> "bad-request", no field errors', async () => {
    const error = await failWith((req) =>
      req.flush(
        { title: 'Invalid request.', status: 400, detail: 'Failed to read parameter.' },
        { status: 400, statusText: 'Bad Request' },
      ),
    );
    expect(error.kind).toBe('bad-request');
    expect(error.hasFieldErrors).toBe(false);
    expect(error.message).toBe(API_ERROR_MESSAGES['bad-request']);
  });

  // QuotesApi sends 401, 403 and 404 with an empty body.
  it.each([
    [401, 'Unauthorized', 'unauthorized'],
    [403, 'Forbidden', 'forbidden'],
    [404, 'Not Found', 'not-found'],
  ] as const)('%i with no body -> "%s" kind with a friendly message', async (status, statusText, kind) => {
    const error = await failWith((req) => req.flush(null, { status, statusText }));
    expect(error.kind).toBe(kind);
    expect(error.status).toBe(status);
    expect(error.message).toBe(API_ERROR_MESSAGES[kind]);
    expect(error.problem).toBeNull();
  });

  it('500 ProblemDetails -> "server"; the message is friendly, not the body', async () => {
    const error = await failWith((req) =>
      req.flush(
        { title: 'An unexpected error occurred.', status: 500, detail: 'Please try again later.' },
        { status: 500, statusText: 'Internal Server Error' },
      ),
    );
    expect(error.kind).toBe('server');
    expect(error.message).toBe('Something went wrong on the server. Please try again later.');
    expect(error.problem?.title).toBe('An unexpected error occurred.');
  });

  it('network error (status 0) -> "network"', async () => {
    const error = await failWith((req) =>
      req.error(new ProgressEvent('error'), { status: 0, statusText: '' }),
    );
    expect(error.kind).toBe('network');
    expect(error.status).toBe(0);
    expect(error.message).toContain('Cannot reach the Quotes API');
  });

  it('5xx with an empty body (dev proxy while the API is down) -> "network"', async () => {
    const error = await failWith((req) =>
      req.flush(null, { status: 500, statusText: 'Internal Server Error' }),
    );
    expect(error.kind).toBe('network');
  });

  it('other statuses -> "unknown"', async () => {
    const error = await failWith((req) => req.flush(null, { status: 409, statusText: 'Conflict' }));
    expect(error.kind).toBe('unknown');
  });

  it('a successful response passes through unchanged', async () => {
    const result = firstValueFrom(http.get('/api/quotes'));
    httpMock.expectOne('/api/quotes').flush([]);
    expect(await result).toEqual([]);
  });
});
