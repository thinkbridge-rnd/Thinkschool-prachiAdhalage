import {
  ApplicationConfig,
  EnvironmentProviders,
  provideBrowserGlobalErrorListeners,
} from '@angular/core';
import { provideHttpClient, withFetch, withInterceptors } from '@angular/common/http';
import {
  Routes,
  provideRouter,
  withNavigationErrorHandler,
  withRouterConfig,
  withViewTransitions,
} from '@angular/router';

import { routes } from './app.routes';
import { API_INTERCEPTORS } from './core/http/api-interceptors';
import { handleNavigationError } from './navigation-error';
import { onViewTransitionCreated } from './view-transitions';

// Zoneless by default in Angular 21: there is no zone.js dependency and no
// provideZoneChangeDetection(), so change detection is driven by signals,
// template events and markForCheck, not by Zone.js patching async APIs.

// The app's Router setup, in one place so tests use the same features.
// - withViewTransitions(): each route change runs inside the browser's
//   document.startViewTransition(), so the old and new page can be animated
//   (CSS in styles.css). Browsers without the API just switch instantly.
//   skipInitialTransition: no animation for the first page load.
//   onViewTransitionCreated: direction for list <-> detail, none for paging.
// - withNavigationErrorHandler(): a navigation that fails (above all, the lazy
//   detail chunk not downloading) shows an alert with a Reload button instead
//   of silently doing nothing. See navigation-error.ts.
//   resolveNavigationPromiseOnError: the error is handled there, so the
//   navigation promise (e.g. from a RouterLink click) resolves false instead
//   of rejecting as an unhandled error.
export function provideAppRouter(appRoutes: Routes = routes): EnvironmentProviders {
  return provideRouter(
    appRoutes,
    withViewTransitions({ skipInitialTransition: true, onViewTransitionCreated }),
    withNavigationErrorHandler(handleNavigationError),
    withRouterConfig({ resolveNavigationPromiseOnError: true }),
  );
}

// HttpClient (fetch backend) with the functional interceptor chain:
// auth -> error -> retry. See core/http/api-interceptors.ts for the order.
export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideAppRouter(),
    provideHttpClient(withFetch(), withInterceptors(API_INTERCEPTORS)),
  ],
};
