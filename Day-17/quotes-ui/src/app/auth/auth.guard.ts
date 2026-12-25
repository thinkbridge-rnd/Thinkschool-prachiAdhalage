import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { AuthService } from './auth.service';

// Functional route guard for the quote routes. It only asks AuthService
// (no token parsing or storage reads here) and sends a signed-out user to
// /login?returnUrl=<the URL they asked for>, so LoginPage can send them back.
//
// A guard only decides what this app shows. It is not security: anyone can
// call the API directly, and QuotesApi checks every token itself.
export const authGuard: CanActivateFn = (_route, state) => {
  if (inject(AuthService).hasValidSession()) {
    return true;
  }
  return inject(Router).createUrlTree(['/login'], { queryParams: { returnUrl: state.url } });
};
