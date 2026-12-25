import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { catchError, throwError } from 'rxjs';
import { toApiError } from './api-error';

// Turns every failed HTTP response into a typed ApiError (see api-error.ts):
// a kind, the status, a friendly message, the field errors of a
// ValidationProblemDetails exactly as the API sent them, and the parsed
// ProblemDetails. Successful responses pass through untouched.
//
// It is registered outside the retry interceptor, so it only sees the final
// result after retries, and the retry interceptor still sees the raw
// HttpErrorResponse status it needs.
export const errorInterceptor: HttpInterceptorFn = (req, next) =>
  next(req).pipe(
    catchError((error: unknown) =>
      throwError(() => (error instanceof HttpErrorResponse ? toApiError(error) : error)),
    ),
  );
