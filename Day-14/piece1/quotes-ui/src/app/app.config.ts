import { ApplicationConfig, provideBrowserGlobalErrorListeners } from '@angular/core';
import { provideHttpClient, withFetch, withInterceptors } from '@angular/common/http';
import { provideRouter } from '@angular/router';

import { routes } from './app.routes';
import { authInterceptor } from './auth/auth.interceptor';

// Zoneless by default in Angular 21: there is no zone.js dependency and no
// provideZoneChangeDetection(), so change detection is driven by signals,
// template events and markForCheck, not by Zone.js patching async APIs.


//Registers the router, HttpClient and authentication interceptor. // in backcend same like builder.services.add()
export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideRouter(routes),
    provideHttpClient(withFetch(), withInterceptors([authInterceptor])),
  ],
};
