import { HttpInterceptorFn } from '@angular/common/http';
import { inject, untracked } from '@angular/core';
import { API_BASE_URL, isQuotesApiUrl } from '../core/api-base-url';
import { AuthService } from './auth.service';

// Adds "Authorization: Bearer <access token>" to QuotesApi requests.
//
// Rules (Day 15):
// - Only QuotesApi requests: "<API_BASE_URL>/api/..." (Day 17). In development
//   the base is '' (relative "/api/...", proxied to http://localhost:5130); in
//   production it is the deployed API's HTTPS origin. Any other URL, including
//   other hosts, look-alike hosts and protocol-relative "//other.site/api/...",
//   never gets the token (see isQuotesApiUrl).
// - No header without a usable token: signed out, empty or blank token.
// - Never overwrite an Authorization header the caller already set.
//
// Day-14 bug fixed here: the old version used setHeaders unconditionally, which
// REPLACED a caller's Authorization header, and it also sent "Bearer    " for a
// blank token. Both were seen failing in auth.spec.ts before this change.
export const authInterceptor: HttpInterceptorFn = (req, next) => {
  if (!isQuotesApiUrl(req.url, inject(API_BASE_URL)) || req.headers.has('Authorization')) {
    return next(req);
  }
  // untracked: HttpClient runs interceptors synchronously when a request is
  // subscribed. App subscribes inside an effect(), so a tracked read here made
  // that effect depend on the session: every sign-in, sign-out or 401 re-sent
  // GET /api/quotes. Reading the token must never create a dependency.
  const auth = inject(AuthService);
  const token = untracked(() => auth.accessToken())?.trim();
  if (!token) {
    return next(req);
  }
  return next(req.clone({ setHeaders: { Authorization: `Bearer ${token}` } }));
};
