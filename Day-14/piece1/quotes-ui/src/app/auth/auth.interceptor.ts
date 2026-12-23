import { HttpInterceptorFn } from '@angular/common/http';
import { inject } from '@angular/core';
import { AuthService } from './auth.service';

// Adds "Authorization: Bearer <access token>" to QuotesApi requests while
// signed in. Only relative /api/ URLs get the token, so it is never sent to
// another origin. Without a session the request goes out unchanged, and the
// API answers 401 for endpoints that need a token.
export const authInterceptor: HttpInterceptorFn = (req, next) => {
  const token = inject(AuthService).accessToken();
  if (!token || !req.url.startsWith('/api/')) {
    return next(req);
  }
  return next(req.clone({ setHeaders: { Authorization: `Bearer ${token}` } }));
};
