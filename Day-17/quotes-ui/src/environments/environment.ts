// Development (ng serve, ng test). Empty base URL: requests stay relative
// ("/api/..."), and the dev server proxies /api to http://localhost:5130
// (proxy.conf.json). Replaced by environment.production.ts in production builds.
// No secrets here or in any environment file: everything in them ships to the browser.
export const environment = {
  apiBaseUrl: '',
};
