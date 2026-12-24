import { HttpInterceptorFn } from '@angular/common/http';
import { inject, untracked } from '@angular/core';
import { AuthService } from './auth.service';

// Adds "Authorization: Bearer <access token>" to QuotesApi requests.
//
// Rules (Day 15):
// - Only QuotesApi requests: relative URLs under /api/. The dev server proxies
//   /api to http://localhost:5130 (proxy.conf.json). Absolute URLs
//   ("https://other.site/api/...") and protocol-relative URLs
//   ("//other.site/api/...") never start with "/api/", so they never get the token.
// - No header without a usable token: signed out, empty or blank token.
// - Never overwrite an Authorization header the caller already set.
//
// Day-14 bug fixed here: the old version used setHeaders unconditionally, which
// REPLACED a caller's Authorization header, and it also sent "Bearer    " for a
// blank token. Both were seen failing in auth.spec.ts before this change.
export const authInterceptor: HttpInterceptorFn = (req, next) => {
  if (!req.url.startsWith('/api/') || req.headers.has('Authorization')) {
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
