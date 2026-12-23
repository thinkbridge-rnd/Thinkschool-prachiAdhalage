import { HttpInterceptorFn } from '@angular/common/http';
import { authInterceptor } from '../../auth/auth.interceptor';
import { errorInterceptor } from './error.interceptor';
import { retryInterceptor } from './retry.interceptor';

// Order matters. A request passes through them top to bottom; the response
// (or error) comes back bottom to top.
//
//   authInterceptor   adds the Bearer token once; every retry reuses that request
//   errorInterceptor  maps the FINAL error (after retries) to ApiError
//   retryInterceptor  closest to the network: sees raw HttpErrorResponse statuses
//
// Used by app.config.ts and by the component tests, so the tests run the
// same chain as the app.
export const API_INTERCEPTORS: HttpInterceptorFn[] = [
  authInterceptor,
  errorInterceptor,
  retryInterceptor,
];
