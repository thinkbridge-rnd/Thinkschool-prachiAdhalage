import { ApplicationConfig, provideBrowserGlobalErrorListeners } from '@angular/core';
import { provideHttpClient, withFetch } from '@angular/common/http';
import { provideRouter } from '@angular/router';

import { routes } from './app.routes';

// Zoneless by default in Angular 21: there is no zone.js dependency and no
// provideZoneChangeDetection(), so change detection is driven by signals,
// template events and markForCheck, not by Zone.js patching async APIs.
export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideRouter(routes),
    provideHttpClient(withFetch()),
  ],
};
