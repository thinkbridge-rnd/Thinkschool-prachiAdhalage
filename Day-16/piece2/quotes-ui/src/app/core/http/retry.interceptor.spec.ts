import { TestBed } from '@angular/core/testing';
import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Observable } from 'rxjs';
import { ApiError } from './api-error';
import { API_INTERCEPTORS } from './api-interceptors';
import { DEFAULT_RETRY_CONFIG, RETRY_CONFIG, retryDelayMs } from './retry.interceptor';

// Runs the app's full chain (auth -> error -> retry) with the DEFAULT retry
// settings (2 retries, 500 ms then 1000 ms) on fake timers.
describe('retryInterceptor', () => {
  let http: HttpClient;
  let httpMock: HttpTestingController;

  beforeEach(() => {
    vi.useFakeTimers();
    TestBed.configureTestingModule({
      providers: [provideHttpClient(withInterceptors(API_INTERCEPTORS)), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpClient);
    httpMock = TestBed.inject(HttpTestingController);
  });

  afterEach(() => {
    httpMock.verify();
    vi.useRealTimers();
  });

  const URL = '/api/quotes?page=1&size=10';
  const unavailable = { status: 503, statusText: 'Service Unavailable' };

  function track<T>(request: Observable<T>) {
    const state: { value?: T; error?: unknown } = {};
    const subscription = request.subscribe({
      next: (value) => (state.value = value),
      error: (error: unknown) => (state.error = error),
    });
    return { state, subscription };
  }

  it('uses 2 retries with exponential backoff: 500 ms, then 1000 ms', () => {
    expect(TestBed.inject(RETRY_CONFIG)).toEqual({ maxRetries: 2, baseDelayMs: 500 });
    expect(retryDelayMs(1, DEFAULT_RETRY_CONFIG)).toBe(500);
    expect(retryDelayMs(2, DEFAULT_RETRY_CONFIG)).toBe(1000);
  });

  it('GET 503 is retried after 500 ms and again after 1000 ms, then succeeds', () => {
    const { state } = track(http.get(URL));

    httpMock.expectOne(URL).flush(null, unavailable); // attempt 1

    vi.advanceTimersByTime(499);
    httpMock.expectNone(URL); // still waiting
    vi.advanceTimersByTime(1);
    httpMock.expectOne(URL).flush(null, unavailable); // attempt 2, at 500 ms

    vi.advanceTimersByTime(999);
    httpMock.expectNone(URL);
    vi.advanceTimersByTime(1);
    httpMock.expectOne(URL).flush([]); // attempt 3, 1000 ms later

    expect(state.value).toEqual([]);
    expect(state.error).toBeUndefined();
  });

  it('gives up after 2 retries (3 requests) and reports one ApiError', () => {
    const { state } = track(http.get(URL));
    httpMock.expectOne(URL).error(new ProgressEvent('error'), { status: 0, statusText: '' });
    vi.advanceTimersByTime(500);
    httpMock.expectOne(URL).error(new ProgressEvent('error'), { status: 0, statusText: '' });
    vi.advanceTimersByTime(1000);
    httpMock.expectOne(URL).error(new ProgressEvent('error'), { status: 0, statusText: '' });

    vi.advanceTimersByTime(10_000);
    httpMock.expectNone(URL); // no 4th request
    expect(state.error).toBeInstanceOf(ApiError);
    expect((state.error as ApiError).kind).toBe('network');
  });

  it.each([
    [400, 'Bad Request'],
    [401, 'Unauthorized'],
    [403, 'Forbidden'],
    [404, 'Not Found'],
  ])('GET %i is not retried', (status, statusText) => {
    const { state } = track(http.get(URL));
    httpMock.expectOne(URL).flush(null, { status, statusText });

    vi.advanceTimersByTime(10_000);
    httpMock.expectNone(URL);
    expect((state.error as ApiError).status).toBe(status);
  });

  it.each(['POST', 'PUT', 'PATCH', 'DELETE'])('%s is never retried, even on 503 or a network error', (method) => {
    const { state } = track(http.request(method, '/api/quotes', { body: { author: 'A', text: 'T' } }));
    httpMock.expectOne('/api/quotes').flush(null, unavailable);
    vi.advanceTimersByTime(10_000);
    httpMock.expectNone('/api/quotes');
    expect(state.error).toBeInstanceOf(ApiError);

    track(http.request(method, '/api/quotes', { body: {} }));
    httpMock.expectOne('/api/quotes').error(new ProgressEvent('error'), { status: 0, statusText: '' });
    vi.advanceTimersByTime(10_000);
    httpMock.expectNone('/api/quotes');
  });

  it('respects cancellation: unsubscribing during the backoff wait sends no more requests', () => {
    const { state, subscription } = track(http.get(URL));
    httpMock.expectOne(URL).flush(null, unavailable);

    vi.advanceTimersByTime(200);
    subscription.unsubscribe(); // e.g. switchMap moved to another page

    vi.advanceTimersByTime(10_000);
    httpMock.expectNone(URL);
    expect(state.value).toBeUndefined();
    expect(state.error).toBeUndefined();
  });

  it('respects cancellation: unsubscribing during a retry aborts that request', () => {
    const { subscription } = track(http.get(URL));
    httpMock.expectOne(URL).flush(null, unavailable);
    vi.advanceTimersByTime(500);
    const retryRequest = httpMock.expectOne(URL);

    subscription.unsubscribe();
    expect(retryRequest.cancelled).toBe(true);
    vi.advanceTimersByTime(10_000);
    httpMock.expectNone(URL);
  });
});
