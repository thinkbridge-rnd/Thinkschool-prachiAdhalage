import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { InjectionToken, inject } from '@angular/core';
import { retry, throwError, timer } from 'rxjs';

export interface RetryConfig {
  // Extra attempts after the first one fails.
  maxRetries: number;
  // Wait before retry n (1-based) = baseDelayMs * 2^(n-1).
  baseDelayMs: number;
}

// Default: 2 retries, waiting 500 ms, then 1000 ms (exponential backoff).
// Worst case for a GET: 3 requests over about 1.5 s plus the request times.
export const DEFAULT_RETRY_CONFIG: RetryConfig = { maxRetries: 2, baseDelayMs: 500 };

export const RETRY_CONFIG = new InjectionToken<RetryConfig>('RETRY_CONFIG', {
  providedIn: 'root',
  factory: () => DEFAULT_RETRY_CONFIG,
});

// Statuses worth retrying: the request may succeed if sent again.
//   0           no response (network error, API restarting)
//   500         QuotesApi unhandled error, or the dev proxy's empty 500 while
//               the API is down
//   502/503/504 gateway or proxy in front of the API
// Never retried: 400 (same input fails the same way), 401 (needs sign-in),
// 403 (needs a permission), 404 (does not exist), and every other status.
const RETRYABLE_STATUSES: ReadonlySet<number> = new Set([0, 500, 502, 503, 504]);

export function retryDelayMs(retryNumber: number, config: RetryConfig): number {
  return config.baseDelayMs * 2 ** (retryNumber - 1);
}

// Retries only GET: reading twice is safe. POST, PUT, PATCH and DELETE are
// never retried automatically: a POST that reached the API before the
// connection failed would create the quote twice.
//
// Cancellation: retry() and timer() are part of the same Observable. When the
// caller unsubscribes (switchMap to a new page, component destroyed), the
// pending wait is cancelled and no further request is sent; an in-flight
// request is aborted by HttpClient.
export const retryInterceptor: HttpInterceptorFn = (req, next) => {
  if (req.method !== 'GET') {
    return next(req);
  }
  const config = inject(RETRY_CONFIG);
  if (config.maxRetries <= 0) {
    return next(req);
  }
  return next(req).pipe(
    retry({
      count: config.maxRetries,
      delay: (error: unknown, retryNumber: number) =>
        error instanceof HttpErrorResponse && RETRYABLE_STATUSES.has(error.status)
          ? timer(retryDelayMs(retryNumber, config))
          : throwError(() => error),
    }),
  );
};

// For tests that are not about retrying: one attempt only.
export const NO_RETRY: RetryConfig = { maxRetries: 0, baseDelayMs: 0 };
