# Day 16: Routing, Lazy Loading, Guards and View Transitions

App: `Day-16/quotes-ui` (copied from `Day-15/quotes-ui`, without `node_modules`, `.angular` or `dist`).
Backend: the unchanged Week-1 QuotesApi (`Day-12/piece2`) on `http://localhost:5130`, reached through the dev proxy (`/api`).
Branch: `day-16`, created from `organization/main` at 65bd882. Nothing committed or pushed.

## 1. Implementation summary

| Requirement | Where | What |
|---|---|---|
| Routes | `app.routes.ts` | `''` → `/quotes`; `/login`; `/quotes`; `/quotes/:id`; `**` → "Page not found" |
| `<router-outlet>` | `app.html` | App is now a shell: a header (brand link, signed-in email, Sign out) plus the outlet |
| Lazy detail | `app.routes.ts` | `loadComponent: () => import('./quotes/quote-detail')`, so the detail page gets its own chunk |
| Guard | `auth/auth.guard.ts` | Functional `CanActivateFn`; asks `AuthService.hasValidSession()`; otherwise redirects to `/login?returnUrl=…` |
| Return after login | `login/login-page.ts`, `auth/return-url.ts` | After sign-in, goes to `returnUrl`, but only if it is an in-app path; otherwise to `/quotes` |
| Route parameter | `quotes/quote-detail.ts`, `quotes/quote-id.ts` | Reads `paramMap`; checks the id is a positive Int32 before calling `GET /api/quotes/{id}` |
| Out-of-date requests | `quote-detail.ts` | `switchMap` over `paramMap` cancels the previous request when `:id` changes |
| View transitions | `app.config.ts`, `view-transitions.ts`, `styles.css` | `withViewTransitions()`; list ↔ detail slides in the direction of travel; paging skips the transition; reduced motion is respected |
| Refresh on a deep URL | `auth/auth.service.ts` | Session kept in `sessionStorage` (see the trade-off in section 5) |
| Failed lazy load | `navigation-error.ts`, `app.config.ts`, `app.html` | `withNavigationErrorHandler()`: if the detail chunk can't be downloaded, an alert with a Reload button appears instead of nothing happening (section 9) |

Reused without changes: `QuoteService`, the `Quote` model, all three interceptors (auth, error, retry), `ApiError` and its friendly messages, the create-quote form, and the validators.

## 2. Files

**New** (all under `Day-16/quotes-ui/src/`):
- `app/auth/auth.guard.ts`, `app/auth/return-url.ts`
- `app/login/login-page.ts`
- `app/not-found/not-found-page.ts`
- `app/quotes/quotes-page.{ts,html,css}` (the list, moved out of the old `App`)
- `app/quotes/quote-detail.{ts,html,css}` (lazy)
- `app/quotes/quote-id.ts`
- `app/view-transitions.ts`
- `app/navigation-error.ts` (the bug fix in section 9)
- `test-setup.ts` (clears `sessionStorage` between tests)
- Specs: `app/auth/auth.guard.spec.ts`, `app/quotes/quotes-page.spec.ts`, `app/quotes/quote-detail.spec.ts`, `app/view-transitions.spec.ts`

**Modified, compared with Day-15:**
- `app/app.{ts,html,css}`: now the shell. The list and detail-panel code moved to the quotes pages. Shows the "page could not be opened" alert (section 9).
- `app/app.routes.ts`
- `app/app.config.ts`: `provideAppRouter()` with view transitions, the navigation error handler and `resolveNavigationPromiseOnError`
- `app/auth/auth.service.ts`: `sessionStorage`, `expiresAt`, `hasValidSession()`
- `app/auth/sign-in.{ts,html}`: form only. Sign-out moved to the header. Focus handling adjusted because the form is now created later (inline after a 401).
- `src/styles.css`: transition CSS
- `angular.json`, `tsconfig.app.json`, `tsconfig.spec.json`: register `test-setup.ts`
- Specs: `app/app.spec.ts` (rewritten for routing), `app/app.http.spec.ts`, `app/auth/auth.spec.ts`, `app/auth/sign-in.spec.ts`

`Day-15/` and the backend were not modified.

## 3. Routing structure

```
/               → redirect to /quotes
/login          LoginPage            (open)
/quotes         QuotesPage           canActivate: [authGuard]   ?page=N in the URL
/quotes/:id     QuoteDetail (lazy)   canActivate: [authGuard]
/**             NotFoundPage         (URL is kept, with a link to /quotes)
```

- The list links are `<a [routerLink]="['/quotes', quote.id]">`. They are links rather than buttons, so open-in-new-tab and Back work.
- The page number moved into the URL (`/quotes?page=2`). Back from a detail page, a refresh or a shared link shows the same page, because the list page is re-created on every visit.
- After every path change (not the first load, and not paging), focus moves to the new page's `<h1>`, so screen readers announce the new page and keyboard focus isn't left on a link that's gone.

## 4. Lazy loading

`app.routes.ts` uses `loadComponent: () => import('./quotes/quote-detail').then((m) => m.QuoteDetail)`, and nothing else imports `QuoteDetail`.

Production build:

```
Initial chunk files | Names         |  Raw size | Estimated transfer size
chunk-BDRRLJKT.js   | -             | 277.71 kB |                76.08 kB
main-EZY4P4DZ.js    | main          |  86.93 kB |                21.73 kB
                    | Initial total | 366.21 kB |                98.30 kB
Lazy chunk files    | Names         |  Raw size | Estimated transfer size
chunk-STWRPN2U.js   | quote-detail  |   3.92 kB |                 1.56 kB
```

- `index.html` loads only `main-EZY4P4DZ.js`, `chunk-BDRRLJKT.js` and the CSS. `chunk-STWRPN2U.js` is referenced only by the dynamic import in `main`.
- The browser network log (section 8) shows it downloaded only when the first detail page opens.
- The guard runs before that download, so a signed-out user never fetches the chunk.
- If the download fails, the user gets an alert with Reload (section 9).

## 5. Authentication guard

```ts
export const authGuard: CanActivateFn = (_route, state) => {
  if (inject(AuthService).hasValidSession()) return true;
  return inject(Router).createUrlTree(['/login'], { queryParams: { returnUrl: state.url } });
};
```

- **No duplicated auth logic.** The guard only asks `AuthService`. `hasValidSession()` is false when there's no session or when `expiresAt` (login time + `expires_in`) has passed; an expired session is also cleared.
- **The guard runs again when only `:id` changes.** That is the default `runGuardsAndResolvers: 'paramsChange'`.
- **Return after login.** `LoginPage` reads `returnUrl` and follows it only if `safeReturnUrl()` accepts it: it must start with a single `/`, and must not start with `//` or `/\` or point at `/login`. Otherwise it goes to `/quotes`. `replaceUrl` keeps `/login` out of history. Opening `/login` while already signed in goes straight on.
- **Sign out** (header) clears the session and goes to `/login`.
- **A 401 on save** (token expired while on `/quotes`) clears the session but stays on the page. The sign-in form appears inline, so the typed quote is kept (same flow as Day 14/15).
- **A guard is not security.** It only decides what the app shows. QuotesApi checks every token itself. In fact `GET /api/quotes` and `GET /api/quotes/{id}` are anonymous in the backend, so the guard is a frontend product rule, not protection of data.

**Trade-off: the session in `sessionStorage`.** Day-15 kept the session in memory only. With guarded routes, that would send every refresh of `/quotes/5` to `/login`.
- Day-16 stores `{ email, accessToken, expiresAt }` in `sessionStorage`: per tab, and gone when the tab closes.
- Corrupt, blank or expired entries are ignored, and blocked storage falls back to an in-memory session.
- The refresh token is not stored. As a result, signing out after a reload can't revoke it (observed in the browser: no `/api/auth/logout` call). Nothing in the app holds that token any more.
- Any script injected into the page (XSS) could read the stored access token, which is valid for at most 15 minutes.

## 6. Route parameter handling

- `QuoteDetail` reads `ActivatedRoute.paramMap`, not a one-off snapshot. The Router reuses the component when only `:id` changes (`/quotes/1` → `/quotes/2`), and a test checks that it's the same instance.
- `parseQuoteId()` accepts only `^[1-9]\d{0,9}$` up to 2,147,483,647, because the backend route is `{id:int}`.
  - Rejected without a request: `abc`, `0`, `-1`, `1.5`, `1e3`, `05`, ` 5`, `0x10`, and anything over Int32. The page shows a role="alert" message: `"abc" is not a valid quote id…`.
  - Checked with curl against the running API: `/api/quotes/abc`, `/0` and `/99999999999` all return the same empty 404 as a missing quote. The browser could never tell "invalid" from "missing", so the check is done before the call.
- `switchMap` over `paramMap`: a new id, or going to an invalid id, unsubscribes the previous request (HttpClient aborts it). Tests where responses arrive out of order show that a late answer or a late error for the old id can't replace the current quote.
- **Errors use the Day-15 chain.**
  - A 404 (no body) becomes `ApiError` kind `not-found`, shown as "Quote 99999 was not found. It may have been deleted." with no Retry button.
  - Other errors show the friendly `ApiError.message` with a Retry button that asks for the same id again.
  - GETs are still retried on network errors and 5xx by `retryInterceptor`.

## 7. View transitions

- **Setup.** `withViewTransitions({ skipInitialTransition: true, onViewTransitionCreated })` inside `provideAppRouter()` in `app.config.ts`.
- **What animates.** The header has `view-transition-name: app-header`, so it stays still. Only `<main>` (`view-transition-name: page`) animates.
- **Default.** A 200 ms cross-fade.
- **List → detail.** The transition gets type `to-detail`: the old page slides out to the left and the new one comes in from the right.
- **Detail → list.** Type `to-list` slides the other way, so the user sees which way they moved.
- **Paging.** A query-only change, so `skipTransition()` is called and the list just updates.
- **Reduced motion.** `prefers-reduced-motion: reduce` turns all view-transition animations off.
- **No support.** In browsers without the API, the page switches instantly. Without transition types it only cross-fades.
- No new dependencies.

## 8. Verification

### 8.1 Automated tests: `npx ng test --watch=false`, 209 passed, 0 failed (13 files)

| Spec | Tests | Covers |
|---|---|---|
| `app.spec.ts` (new) | 23 | Real routes + shell + interceptors: `/` → `/quotes`; list loads; clicking a quote → `/quotes/2` (lazy) → `GET /api/quotes/2` with Bearer; title and focus; refresh of a detail URL; `/quotes/abc` makes no request; `/quotes/99999` shows not found; unknown URL; `/login` while signed in; sign-out; signed out → `/login?returnUrl=…` → back after sign-in; unsafe `returnUrl` ×4; expired stored session; session expiring while the app is open; paging keeps focus; route table (lazy, guarded routes); **lazy chunk fails to load ×3** (alert shown, Reload loads `/quotes/3`, a later navigation clears it) |
| `quotes/quote-detail.spec.ts` (new) | 34 | Id read from route; all fields; invalid ids ×8 with no request; 404; 500 + Retry; network error; component reuse on `:id` change; HTTP race; valid → invalid cancels; back link; out-of-order response race ×2; `parseQuoteId` ×15 |
| `quotes/quotes-page.spec.ts` (new, ported from the old app.spec) | 26 | List states, search, `track`, paging through `?page=`, direct `/quotes?page=3`, page race, create reload, inline sign-in after a 401 with focus hand-back, second-401 focus, log effect, `parsePage` ×8 |
| `auth/auth.guard.spec.ts` (new) | 18 | Allow; redirect with `returnUrl`; expiry; `safeReturnUrl` ×15 |
| `auth/auth.spec.ts` (+11) | 21 | Storage contents (no refresh token); reload keeps the Bearer token; sign-out/clear remove the stored session; no logout call after reload; 5 bad stored values; expiry; blocked storage |
| `view-transitions.spec.ts` (new) | 5 | `to-detail`, `to-list`, paging skipped, cross-fade cases, no types API |
| `auth/sign-in.spec.ts` | 6 | Updated for the form-only component; focus-request baseline |
| `app.http.spec.ts` | 7 | Same scenarios as Day-15, now behind guard → login → `returnUrl` |
| Unchanged from Day-15 | 69 | Retry 13, error 11, create form 28, validators 15, service 2 |

Total: 23 + 34 + 26 + 18 + 21 + 5 + 6 + 7 + 69 = 209.

**Mutation check.** Each change below was made on purpose, the suite was run, and the file was restored. Afterwards the sources matched an md5 snapshot taken before.

| Deliberate break | Tests failing |
|---|---|
| Guard always returns `true` | 14+ (output cut at 14): guard spec, signed-out routing tests, app.http |
| No id validation (only `null` rejected) | 14 (`abc` stays caught by the Int32 cap: `Number('abc')` is NaN) |
| `mergeMap` instead of `switchMap` in detail | 4 (both race suites) |
| Day-15 focus check (`=== 0`) in SignIn | 2 |
| Return-focus hook on SignIn's own injector | 1 (401 flow) |
| `returnUrl` not sanitised | 11 |
| No expiry check in `hasValidSession` | 3 |
| Detail route eager (`component: QuoteDetail`) | 1 (route table) |
| Focus heading on every navigation, including paging | 0 at first. **No test covered it**, so one was added; now 1 fails |
| `withNavigationErrorHandler` removed (the section 9 bug back) | 3 (all three lazy-load-failure tests) |

### 8.2 Production build: `npx ng build`

Succeeded, with no warnings. Sizes are in section 4: initial 366.21 kB raw / 98.30 kB transfer, plus the lazy `quote-detail` chunk at 3.92 kB.


### 8.3 Browser Verification

The following scenarios were tested:

- Accessing `/quotes` while signed out redirected to the login page.
- Successful login redirected to the quotes list, and the API returned all 9 quotes.
- Selecting a quote navigated to its detail page and displayed the correct quote.
- Refreshing a quote detail URL worked correctly.
- Authenticated users could access protected routes, while unauthenticated users were redirected to login.
- Invalid IDs such as `/quotes/abc` were handled without making an API request.
- Nonexistent IDs such as `/quotes/99999` displayed an appropriate not-found message.
- Unknown routes displayed the Page Not Found screen.
- Lazy loading was verified: the quote detail JavaScript chunk was not loaded initially and was requested when opening a detail page.
- View Transitions between the quotes list and detail page were verified.
- A lazy-loading failure was identified and fixed. After the fix, the application displayed a recovery message and successfully loaded the detail page after reloading.




## 9. Real bug found and fixed

**Bug: if the lazy detail page fails to download, clicking a quote does nothing and the user is never told why.**

- **Where:** `app.routes.ts` loads the detail page with `loadComponent: () => import('./quotes/quote-detail')`. When that `import()` fails, the Router cancels the navigation with a `NavigationError`. Nothing in the app handled it (no `withNavigationErrorHandler`), so the error went only to the console.
- **When it happens:**
  
  - **Offline or flaky network:** the user loads the list, then loses connection before opening a quote.
  - **Blocked request:** a proxy or browser extension blocks the `.js` file.

- **How it was found:** looking for what could go wrong with today's lazy loading, then reproducing it in headless Chrome against the production build and the real API. The browser answered 404 for the detail chunk and the script clicked a quote:

  ```
  BLOCKED /chunk-3ZL2RCRZ.js
  console.error: ERROR TypeError: Failed to fetch dynamically imported module: …/chunk-3ZL2RCRZ.js
  url after click: /quotes        ← still on the list
  any alert on page: null         ← no message at all
  (clicking again: the same)
  ```

- **Fix:**
  - `navigation-error.ts`: `handleNavigationError` stores the URL the user wanted in a small `NavigationErrorState` signal.
  - `app.config.ts`: `provideAppRouter()` adds `withNavigationErrorHandler(handleNavigationError)` and `withRouterConfig({ resolveNavigationPromiseOnError: true })`. Because the error is now handled, the navigation promise resolves `false` instead of rejecting unhandled.
  - The app header shows a role="alert": "This page could not be opened. Check your connection, then reload to get the latest version of the app." with a **Reload** button.
  - Reload does a full page load of the URL the user wanted (`LOAD_PAGE`, `location.assign`). That also fixes the redeploy case, because a full load fetches the new `index.html` and the new chunk names.
  - The next navigation that succeeds removes the alert.
- **Tests** (`app.spec.ts`; real routes, except that the detail `import()` rejects the way Chrome reports it):
  1. Clicking a quote shows the alert, the URL stays `/quotes`, and no `GET /api/quotes/3` is sent.
  2. Reload asks for a full load of `/quotes/3`.
  3. A later navigation that works removes the alert.
  - With `withNavigationErrorHandler` removed, all 3 fail. With the fix, 209/209 pass.
- **Browser, after the fix:** with the chunk answered 404, clicking a quote showed the alert (role="alert") and the URL stayed `/quotes`. Once the chunk was served again, Reload opened `/quotes/3` with the quote and the alert was gone .

## 10. API contract impact analysis

| If the backend changed… | What breaks in the frontend | Where to change it | Caught by |
|---|---|---|---|
| **Detail URL** (e.g. `/api/v2/quotes/{id}` or `/api/quote?id=`) | Every detail page shows the 404 "not found" state (wrong path), or the network message if the proxy has no route. The route `/quotes/:id` itself can stay. | Only `QuoteService.getQuoteById` (`baseUrl`) and the `/api` proxy. Also `authInterceptor` if the prefix leaves `/api/`: it adds the token only to `/api/` URLs. | Characterization tests (Day-15) against the real API; the frontend specs mock the URL and would still pass. |
| **ID type** (e.g. GUID or slug instead of int) | `parseQuoteId` would reject every real id as "not a valid quote id" and send no request. `Quote.id: number`, the route links and the page heading would all be wrong. | `quote-id.ts` (new validation rule), `Quote.id` type, `DetailState`, `getQuoteById(id)`. The route path stays. | TypeScript would flag the numeric uses once the model type changes. |
| **ID field name** (e.g. `quoteId`) | `quote.id` is `undefined`: list links become `/quotes/undefined` (shown as invalid), `track quote.id` breaks row reuse, and the detail shows no id. No compile error, because the JSON isn't validated at runtime. | `Quote` model, or a mapping step in `QuoteService`. | Characterization tests and the browser; unit tests use the old shape. |
| **Response structure** (e.g. `{ data: {...} }` or a paging envelope for the list) | The detail page renders empty fields (`quote.text` undefined) and the date shows "Unknown". The list `@for` fails on a non-array, or shows nothing. | `QuoteService` (unwrap with `map`) and the model. Components stay the same. | Characterization tests, and recorded JSON bodies in the specs if they are updated. |
| **Auth requirements** (e.g. detail GET needs `quotes.read`) | Today the GETs are anonymous and the guard is only a UX rule. With a new requirement, a token without the right scope gets 401 (shown as "session expired" with the inline sign-in) or 403 ("You do not have permission"). An expired token that passes `expiresAt` because of clock skew would 401 on the first call. The guard would then need roles or claims (decode the JWT, or a `/me` endpoint), still only for UX. | `authGuard` / `AuthService`, and the error states on the detail page (it has no special 401 handling today). | Not covered: the current tests assume anonymous GETs. |
| **Error format** (e.g. 404 with a JSON body, or ProblemDetails with other field names) | A 404 still maps to `not-found` by status. If a 404 gained a ValidationProblem body, it would still be `not-found`. A 400 or 500 without `title`/`status`/`errors`/`type` is no longer recognised as ProblemDetails, so a 5xx without it is treated as a network error (the dev-proxy rule). Field errors with differently named keys are ignored by the form. | `core/http/api-error.ts` (`toApiError`, `parseProblemDetails`) only; components read `ApiError`. | `error.interceptor.spec.ts`, with bodies copied from the real API. |

Because components only use `QuoteService` and `ApiError`, most changes stay in those two files. The exceptions are the id type, which also affects `parseQuoteId` and the route links, and auth, which affects the guard.


## 11 Brief to the agent :

```

### Implement


 Implemeny in `Day-16/quotes-ui/`

The latest completed Angular frontend is in:

`Day-15/quotes-ui/`

Use the Day-15 frontend as the starting point. Copy the required application source and configuration into `Day-16/quotes-ui/`, including its existing authentication, API services, models, interceptors, error handling, and styling.

Important:
- Do not modify or delete anything inside `Day-15/`.
- Do not copy unnecessary build outputs or `node_modules`.
- Preserve the existing Day-15 implementation.
- Inspect the existing project before making changes. Reuse its patterns instead of rebuilding existing functionality.

## 3. Day-16 assignment requirements

Implement the following features in `Day-16/quotes-ui/`.

### A. Angular Routing

Configure Angular routing with these routes:

- `/quotes` — Quotes list page.
- `/quotes/:id` — Individual quote detail page.
- `/login` — Existing login page.
- A sensible fallback route for unknown URLs.

Use the Angular Router and `<router-outlet>` appropriately.

### B. Lazy Loading

Implement lazy loading for the quote detail page using `loadComponent` or an appropriate lazy-loaded route configuration.

The quote detail component must not be eagerly loaded with the initial application bundle.

Verify this in the browser's Network tab by checking that the detail component's JavaScript chunk loads when navigating to the detail route.

### C. Functional Authentication Guard

Implement a functional `CanActivateFn` authentication guard.

Requirements:
- Reuse the existing `AuthService` and its authentication state.
- Authenticated users should be allowed to access protected quote routes.
- Unauthenticated users should be redirected to `/login`.
- Preserve the originally requested URL where appropriate, so the user can return after login.
- Avoid duplicating authentication logic.

Remember: frontend route guards are not a replacement for backend authorization.

### D. Route Parameters and Quote Details

Use the route parameter `:id` to retrieve the selected quote.

Actual backend endpoint:

`GET /api/quotes/{id}`

The existing quote model uses `id` as a number.

Requirements:
- Read the ID using Angular Router APIs.
- Validate that it is a positive integer before making the API request.
- Handle invalid IDs such as `/quotes/abc` without sending an invalid API request.
- Handle missing quotes and API errors using the existing error-handling implementation.
- Reuse the existing typed `QuoteService` and `Quote` model.
- Handle route changes correctly so an outdated request does not overwrite the currently selected quote.

### E. View Transitions

Enable Angular Router View Transitions using the appropriate Angular API, such as `withViewTransitions()` with `provideRouter()`.

Implement a simple, meaningful transition between the quotes list and quote detail views.

Do not add unnecessary animations or dependencies.

## 4. Actual backend API contract

Use the existing Week-1 ASP.NET Core Quotes API.

Backend URL:

`http://localhost:5130`

Endpoints:

- `GET /api/quotes?page=1&size=10` — returns a plain JSON array.
- `GET /api/quotes/{id}` — returns an individual quote.

The quote model includes:
- `id`
- `author`
- `text`
- `ownerId`
- `isDeleted`
- `createdAt`

Do not invent endpoints or change the backend API to make the frontend work.

Use the existing Day-15 API service, authentication interceptor, error interceptor, and retry interceptor wherever appropriate.

5. Testing and Verification

Automated testing — Claude must perform

Add/update unit tests for routing, lazy loading configuration, route parameters and authentication guards.

Test valid IDs, invalid IDs (/quotes/abc) and nonexistent quotes (/quotes/99999).

Verify existing authentication and API error handling.

Run npx ng test --watch=false.

Run npx ng build.

Fix failures caused by your changes and rerun tests.




## 6. API contract impact analysis

Add a file:

`Day-16/DAY16-SUBMISSION.md`

Explain how frontend routing and quote details would be affected if the backend changed:
- The detail endpoint URL.
- The quote ID type or field name.
- The response JSON structure.
- Authentication requirements.
- Error response format.

## 8. Final documentation

In `Day-16/DAY16-SUBMISSION.md`, include:

- Implementation summary.
- Files created and modified.
- Routing structure.
- Lazy-loading implementation.
- Authentication guard logic.
- Route parameter handling.
- View Transition implementation.
- Tests executed and results.
- Production build result.
- API contract impact analysis.
- Any limitations or checks that could not be completed.

Clearly distinguish automated test results from manual browser verification. Do not claim browser checks passed unless they were actually performed.

## Important working rules

- Work only inside `Day-16/` for application changes.
- Do not modify Day-12, Day-13, Day-14, or Day-15.
- Do not modify the backend.
- Do not introduce unnecessary libraries or overengineer the solution.
- Inspect existing code before implementing anything.
- Keep TypeScript strictly typed.
- Follow the existing project's coding conventions.
- Do not commit or push anything.
- Do not claim a feature or test is complete without verifying it.



```