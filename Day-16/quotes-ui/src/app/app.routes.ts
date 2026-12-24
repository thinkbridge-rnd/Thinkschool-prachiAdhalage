import { Routes } from '@angular/router';
import { authGuard } from './auth/auth.guard';
import { LoginPage } from './login/login-page';
import { NotFoundPage } from './not-found/not-found-page';
import { QuotesPage } from './quotes/quotes-page';

// Order matters only for '**', which must be last.
export const routes: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'quotes' },
  { path: 'login', component: LoginPage, title: 'Sign in · Quotes' },
  {
    path: 'quotes',
    canActivate: [authGuard],
    component: QuotesPage,
    title: 'Quotes',
  },
  {
    // Lazy: the dynamic import() makes the build put QuoteDetail in its own
    // chunk, downloaded the first time a /quotes/:id URL is opened. The
    // guard runs before that download, so a signed-out user never fetches it.
    // The guard runs again when only :id changes (runGuardsAndResolvers
    // defaults to 'paramsChange').
    path: 'quotes/:id',
    canActivate: [authGuard],
    loadComponent: () => import('./quotes/quote-detail').then((m) => m.QuoteDetail),
    title: 'Quote · Quotes',
  },
  { path: '**', component: NotFoundPage, title: 'Page not found · Quotes' },
];
