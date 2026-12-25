import { InjectionToken } from '@angular/core';
import { environment } from '../../environments/environment';

// Origin of QuotesApi, without a trailing slash. '' in development (relative
// URLs through the dev-server proxy), the HTTPS Container App URL in
// production (environment.production.ts). A token so tests can set it.
export const API_BASE_URL = new InjectionToken<string>('API_BASE_URL', {
  providedIn: 'root',
  factory: () => environment.apiBaseUrl.replace(/\/+$/, ''),
});

// True only for QuotesApi requests: "<base>/api/...". With base '' that is a
// relative "/api/..." URL. The trailing "/" after the base stops look-alike
// hosts ("https://api.example.io.evil.com/api/...") from matching, and a
// protocol-relative "//other.site/api/..." never starts with "/api/".
export function isQuotesApiUrl(url: string, baseUrl: string): boolean {
  return url.startsWith(`${baseUrl}/api/`);
}
