import { ApplicationConfig, provideBrowserGlobalErrorListeners } from '@angular/core';
import { provideHttpClient, withFetch, withInterceptors } from '@angular/common/http';
import { provideRouter } from '@angular/router';

import { routes } from './app.routes';
import { API_INTERCEPTORS } from './core/http/api-interceptors';

// Zoneless by default in Angular 21: there is no zone.js dependency and no
// provideZoneChangeDetection(), so change detection is driven by signals,
// template events and markForCheck, not by Zone.js patching async APIs.

// HttpClient (fetch backend) with the functional interceptor chain:
// auth -> error -> retry. See core/http/api-interceptors.ts for the order.
// Like builder.Services.Add...() plus middleware registration in the backend.
export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideRouter(routes),
    provideHttpClient(withFetch(), withInterceptors(API_INTERCEPTORS)),
  ],
};
