import { DOCUMENT } from '@angular/common';
import { Injectable, InjectionToken, inject, signal } from '@angular/core';
import { NavigationError } from '@angular/router';

// A navigation can fail before any page code runs. The usual case is the lazy
// quote-detail chunk not downloading: offline, a flaky network, or a tab
// opened before a redeploy asking for an old chunk file name that no longer
// exists. The Router then cancels the navigation with NavigationError; without
// a handler the click simply does nothing and the error is only in the console.
// The detail page's own error states cannot help: they are in the chunk that
// failed. The interceptors cannot either: the chunk is fetched by the browser's
// module loader, not by HttpClient.

// The URL the user tried to open, while the "could not be opened" alert shows.
@Injectable({ providedIn: 'root' })
export class NavigationErrorState {
  readonly failedUrl = signal<string | null>(null);
}

// Full page load of a URL. A token so tests can replace it (jsdom cannot
// navigate). A full load fetches the current index.html, so after a redeploy
// it also gets the new chunk names.
export const LOAD_PAGE = new InjectionToken<(url: string) => void>('LOAD_PAGE', {
  providedIn: 'root',
  factory: () => {
    const location = inject(DOCUMENT).location;
    return (url: string) => location.assign(url);
  },
});

// Given to withNavigationErrorHandler() in app.config.ts. Runs in an injection
// context. Returns nothing, so the Router still reports the error as usual.
export function handleNavigationError(error: NavigationError): void {
  inject(NavigationErrorState).failedUrl.set(error.url);
}
