# Day 17 — Verification log

Everything below was actually run, on 2026-12-24/25 (UTC). Scripts never printed tokens: Authorization headers are reported only as present or absent, and JWTs only by claim *names* and non-secret claim values. Screenshots and Lighthouse reports are in `Day-17/submission/evidence/`.

| | |
|---|---|
| Live SWA URL | https://yellow-ocean-0cb9c9a00.5.azurestaticapps.net |
| Live API URL | https://quotes-api-day17.wonderfulfield-cabdcb26.centralindia.azurecontainerapps.io |
| API image | `thinkschoolacr6357.azurecr.io/quotes-api-day17:day17-202612250215` (revision `quotes-api-day17--0000002`) |
| Frontend build deployed | `main-WYA2OC45.js` (initial 368.69 kB raw / 98.92 kB transfer) |

## 1. Automated tests

| Suite | Result |
|---|---|
| Frontend `ng test` (Vitest) | **247 / 247 passed** (240 existing + 7 new in `core/api-base-url.spec.ts`) |
| Mutation check: the old interceptor check `startsWith('/api/')` put back | 2 failed / 245: "QuoteService calls <API>/api/quotes with the Bearer token", "never sends the token to other origins or look-alike hosts". Restored afterwards |
| Frontend production build | OK, no budget warnings |
| API unit (`Quotes.Tests.Unit`) | **151 / 151 passed** (final code) |
| API integration (`QuotesApi.Tests`, Testcontainers SQL Server) | **137 / 137 passed** on the earlier code (before the final "clear only on retry" tweak to RefreshTokenService); after the tweak, the refresh + retry subset passed 9 / 9. The final full rerun was **stopped by Claude Code because the system ran low on memory**, so a full integration run on the final code is still outstanding |
| `SqlServerRetryStrategyTests` before the RefreshTokenService fix | 1 failed: `InvalidOperationException: The configured execution strategy 'SqlServerRetryingExecutionStrategy' does not support user-initiated transactions` |

## 2. Deployed API endpoints (`verify-api.cjs`, final run: 22 / 22 passed)

| Check | Result |
|---|---|
| Cold start (scaled to zero + serverless DB auto-paused) | first `GET /api/quotes` took **73.7 s** and returned **200**: the DB resumed and the retry strategy covered it |
| `POST /api/auth/login` wrong password | 401 |
| `POST /api/auth/login` valid | 200; fields `access_token, refresh_token, expires_in`; `expires_in=900` |
| JWT claims (names and values only) | `scope=quotes.write`; `nameidentifier=1`; `iss=QuotesApi`; `aud=QuotesApiClient` |
| `GET /api/quotes?page=1&size=10` | 200, **plain array**, length 10, ids 300002, 300003, 300005…; fields `id, ownerId, author, text, isDeleted, createdAt` |
| `GET /api/quotes?page=2&size=10` | 200, length 10, first id 300013 |
| `GET /api/quotes?page=0` | 400 `{"page":["Page must be at least 1."]}` |
| `GET /api/quotes/300002` | 200 "Patience is the beginning of wisdom. #0" (Ada Achebe) |
| `GET /api/quotes/999999999` | 404, empty body |
| `GET /api/quotes/300001` (soft-deleted in the migrated data) | 404 |
| `POST /api/quotes` without token / with invalid token | 401 / 401 |
| `POST /api/quotes` `{author:"", text:""}` with JWT | 400 `application/problem+json`, `{"author":["Author is required."],"text":["Quote text is required."]}` |
| `POST /api/quotes` valid with JWT | 201, id 350005, ownerId 1, `Location /api/quotes/350005` |
| `GET /api/quotes/350005` | 200 (read back from Azure SQL) |
| `DELETE /api/quotes/350005` without token / with owner JWT | 401 / 204 |
| `GET /api/quotes/350005` after delete | 404 (soft delete) |
| `POST /api/auth/refresh` | 200, new pair (works under the SQL retry strategy) |
| same refresh token again (reuse) | 401 |
| CORS `GET` with `Origin: <SWA>` | `Access-Control-Allow-Origin: https://yellow-ocean-0cb9c9a00.5.azurestaticapps.net` |
| CORS preflight `OPTIONS POST` | 204, `Allow-Methods: GET,POST,DELETE`, `Allow-Headers: Authorization,Content-Type` |
| CORS with `Origin: https://evil.example` | no `Access-Control-Allow-Origin` |

Every quote the checks created was soft-deleted by the same check (ids 350002–350005).

## 3. Managed Identity evidence (server side)

1. **App configuration** (`az containerapp show`; secret values not displayed):
   - `ConnectionStrings__QuotesDbSqlServer = Server=tcp:quotes-sql-prachi…;Database=QuotesDb;Authentication=Active Directory Managed Identity;Encrypt=True;…`: no `User ID`, no `Password`;
   - `Jwt__SigningKey = secretref:jwt-signing-key` (the only secret, and unrelated to SQL);
   - identity `SystemAssigned, UserAssigned`, principal `7f4419db-fa58-4a57-8127-fa37aa9b02a9`.
2. **API startup log** (revision 0000002):
   `Database:Provider is SqlServer; server tcp:quotes-sql-prachi.database.windows.net,1433, database QuotesDb, authentication ActiveDirectoryManagedIdentity, password set: False.`
3. **Azure SQL sees the identity log in.** `sys.dm_exec_sessions`, queried as the admin right after an API request:

   | login_name | program_name |
   |---|---|
   | `fbdd8286-8b71-4cfe-8829-f45e56e2abe7@a5cfd5f8-e99d-41c7-915e-fb012deb6b8f` | `EFCore/10.0.15 (Ubuntu 24.04.5 LTS X64)` |

   `fbdd8286-…` is the appId of the service principal `quotes-api-day17` (type `ManagedIdentity`, Microsoft Graph), and `a5cfd5f8-…` is the subscription tenant. It is the API's EF Core connection, authenticated as the Managed Identity.
4. **Database user:** `quotes-api-day17 | EXTERNAL_USER | EXTERNAL | sid = fbdd8286-…`. Roles are `db_datareader` and `db_datawriter` only; there are 0 explicit permissions besides CONNECT.
5. **Least privilege** (`EXECUTE AS USER = 'quotes-api-day17'`): SELECT 1, INSERT 1, ALTER TABLE 0, CREATE TABLE 0, ALTER ANY USER 0, db_owner 0.
6. **The server only accepts Entra:** `azureAdOnlyAuthentication = true`, so a SQL password could not be used even if one existed.

## 4. No stored database secret

- Scanned `Day-17/**` and the new workflow for `password=`, `pwd=`, `clientsecret`, `client_secret`, `apiKey`, `AccountKey`, private keys and JWT-shaped strings. Two hits, both harmless: a deliberate fake `?apiKey=super-secret-value` in `TracingIntegrationTests` (it checks that query strings are redacted), and integrity hashes in `package-lock.json`.
- `appsettings.json` holds only the local SQLite string. The Angular environment files hold only the public API URL. The workflow holds only a reference to the SWA deployment-token secret.
- No app registration and no client secret were created. The SWA deployment token was used only as a shell variable for `swa deploy`.
- The temporary firewall rule `temp-migration-client` was **deleted**; only `AllowAllWindowsAzureIps` remains.

## 5. Live browser checklist (headless Chrome on the live SWA, `browser-checklist.cjs`: 16 passed, #13 (403) not reproducible)

| # | Check | Observed |
|---|---|---|
| 1 | Frontend loads | 200; `/quotes` → guard → `/login?returnUrl=%2Fquotes`, sign-in form shown |
| 2 | Login works | `POST https://quotes-api-day17…/api/auth/login` 200; header "Signed in as test@example.com"; on `/quotes` |
| 3 | List from the real API | `GET https://quotes-api-day17…/api/quotes?page=1&size=10` 200, Authorization sent: true, 10 quotes |
| 4 | Detail | link → `/quotes/300013`, lazy chunk loaded, `GET /api/quotes/300013` 200 |
| 5 | Search | "1 of 10 quotes on this page match "Patience"" |
| 6 | Pagination | Next → `/quotes?page=2`, `GET …page=2&size=10` 200, "Page 2", different first quote |
| 7 | Create with JWT | `POST /api/quotes` 201, Authorization sent: true; "Quote saved: … (id 350004)" |
| 8 | Validation errors | client side: "Author is required." / "Quote text is required."; server side (the request body was replaced in flight with an invalid one): API 400 → "The quote was not saved. Fix the highlighted fields…" and the API's "Author is required." on the field |
| 9 | Empty state | `/quotes?page=99999` → real API 200 `[]` → "No quotes on this page."; search with no match → "No quotes on this page match …" |
| 10 | API unavailable | API host requests refused in the browser (**simulated outage**) → "Cannot reach the Quotes API. Check your connection and that the API is running, then try again."; Retry after restoring → list shown |
| 11 | Invalid id | `/quotes/abc` → ""abc" is not a valid quote id…" (no API call); `/quotes/999999999` → API 404 → "Quote 999999999 was not found. It may have been deleted."; `/quotes/300001` (soft-deleted) → not found |
| 12 | 401 | stored access token tampered → `POST /api/quotes` → **401** |
| 13 | 403 | **Not reachable live**: the only user owns every quote (checked in the source data: OwnerId 1 for all 50,001) and always gets `quotes.write`. 403 handling is covered by the frontend unit tests and the API's policy integration tests |
| 14 | Failed / invalid token | wrong password → API 401 → "Email or password is incorrect.", still on /login; tampered token → "You are not signed in, or your session has expired…" + Sign in button, session cleared |
| 15 | Logout + protected routes | `POST /api/auth/logout` 200; signed out; `/quotes/300002` → `/login?returnUrl=%2Fquotes%2F300002` |

Network summary for the whole run: every API request went to `quotes-api-day17.wonderfulfield-cabdcb26.centralindia.azurecontainerapps.io`, **0 requests to localhost**, **0 Authorization headers sent to any non-API host**. The console errors were only the 401, 404, 400 and connection-refused responses the checks caused on purpose.

The first run had one failure (#15). Investigation showed **my script** was wrong: it expected 204 from logout (the API returns 200) and clicked before re-login settled. An isolated probe confirmed the app behaves correctly; the script was fixed and rerun.

SWA hosting checks: `/`, `/quotes`, `/quotes/300002`, `/login` and unknown paths all return `index.html` (200); all six security headers are present on responses; hashed JS is served `immutable`.

## 6. Loading, error and empty states

Loading ("Loading quotes…", "Loading quote …"), error (#10), empty (#9) and not-found (#11) were all seen live as above. Screenshots: `evidence/03-list.png`, `09-empty.png`, `10-api-unavailable.png`, `11-not-found.png`, `14a-failed-login.png`, `14b-invalid-token.png`, `15-logged-out.png`.

## 7. Lighthouse (live SWA URL `/`, which lands on `/login?returnUrl=%2Fquotes`)

Lighthouse 12.8.2, headless Chrome, default settings (simulated throttling). Mobile = Moto G Power profile, 4× CPU slowdown, slow 4G. Desktop = `--preset=desktop`.

**Full report** (`evidence/lighthouse-*.report.{html,json}`), deployed build `main-WYA2OC45`:

| Profile | Performance | Accessibility | Best Practices | SEO | FCP | LCP | TBT | CLS | SI |
|---|---|---|---|---|---|---|---|---|---|
| Desktop | **100** | 100 | 100 | 90 | 0.4 s | 0.4 s | 40 ms | 0 | 0.7 s |
| Mobile | **93** | 100 | 100 | 90 | 1.4 s | 1.4 s | 330 ms | 0 | 1.9 s |

More mobile runs of the same build (performance only), laptop at normal speed (Lighthouse benchmarkIndex 1230–1694): **99, 93, 95**. So the mobile scores were **93, 99, 93, 95**, median 94.

**Result: desktop meets the target (100). Mobile does not reliably reach 95; it varies between 93 and 99.** The ≥ 95 mobile target is therefore **not confirmed**.

What limits mobile (from the report and a CPU profile):
- LCP, FCP and CLS are already good (1.4 s, 1.4 s, 0). The whole gap is **Total Blocking Time**: one 300–390 ms task (under 4× slowdown) in the Angular framework chunk.
- CPU profile of the first load, 4× slowdown, mapped through source maps: `@angular/core` 388 ms, `@angular/router` 206 ms, `rxjs` 116 ms, `@angular/forms` 58 ms, platform-browser 44 ms, **app code 25 ms**. The cost is framework start-up, not app code.

Optimisations tried, measured, and reverted because they did not help:
1. Lazy-loading `QuotesPage`: initial JS 368.7 → 321.2 kB, but mobile scores were 91, 94, 94, 96, 93 (no change).
2. Checked for view transitions starting on first load: there were none (that hypothesis was wrong).
3. Loading `/login` directly, skipping the `/` → `/quotes` → `/login` redirect chain: 94, 95, 95, 94 (no real change).
4. `withEnabledBlockingInitialNavigation()`: interleaved A/B on preview environments, same conditions: without it 88, 88, 88, 88; with it 87, 86, 88, 84 (no gain).

Measurement caveats, stated honestly:
- During experiments 4 and later, the laptop was **on battery** (36%, discharging). Lighthouse's benchmarkIndex fell to about 500–600 (from 1200–1700) and every score dropped to 84–88. Those runs are only used for the A/B comparison, not as scores.
- A calibrated PageSpeed Insights run was attempted and refused (HTTP 429, anonymous daily quota exceeded), so there is **no calibrated mobile score yet**.

**To finish:** run Lighthouse mobile again on AC power (or on https://pagespeed.web.dev), several runs. If the median is still below 95, the next real lever is reducing framework start-up work (for example, deferring the router's initial navigation work, or prerendering `/login` as static HTML), which is a larger change than this assignment's "minimal changes" rule allowed without approval.

## 8. Bugs caught and fixed

### 8.1 Primary bug: the SQL retry strategy broke refresh-token rotation (every `/api/auth/refresh` returned 500)

1. **Issue.** For Azure SQL serverless I enabled `EnableRetryOnFailure` (auto-pause resume returns transient error 40613). `RefreshTokenService.RotateAsync` opens its own Serializable transaction with an `UPDLOCK, HOLDLOCK` read. EF Core's retrying strategy refuses user-started transactions, so in Azure every token refresh would throw `InvalidOperationException` → 500.
2. **Detection.** Code review of what the retry change touches, then reproduced with a new integration test (`SqlServerRetryStrategyTests`) on real SQL Server with the production `UseQuotesSqlServer()` options. It failed with *"The configured execution strategy 'SqlServerRetryingExecutionStrategy' does not support user-initiated transactions."* The existing tests could not catch it, because the test factory configures its own `UseSqlServer` without retries.
3. **Root cause.** A retrying strategy has to own the whole unit of work it may replay, and a manual `BeginTransaction` outside it can't be replayed.
4. **Fix.** The whole rotation, transaction included, runs inside `Database.CreateExecutionStrategy().ExecuteAsync(...)`, so it is retried as one unit. The first version cleared the change tracker on every attempt. The **unit suite caught that**: `RotateAsync_WithExpiredToken_RevokesAndReturnsNoUser` failed ("Expected token.IsRevoked to be True"), because clearing detached the caller's tracked entity. The final version clears only before a retry.
5. **Verification.** The new test passes; unit tests 151/151; refresh + retry integration subset 9/9 (the full integration suite passed 137/137 just before the final tweak; its rerun was stopped for low memory). **Live:** `POST /api/auth/refresh` → 200 with a new pair, and replaying the old token → 401 (reuse detection still works).

### 8.2 Alpine image + SqlClient: every database call returned 500 in Azure

- **Detected** live: after the first deploy, every endpoint touching the database returned 500. The container log showed `System.NotSupportedException: Globalization Invariant Mode is not supported` from `SqlConnection.TryOpen`.
- **Root cause:** the Week-1 image is `aspnet:10.0-alpine`, which has no ICU and runs globalization-invariant, and `Microsoft.Data.SqlClient` refuses that. It was invisible before because Week-1 used SQLite.
- **Fix:** base image `aspnet:10.0-noble-chiseled-extra` (still non-root and minimal, with ICU).
- **Verified:** the 22/22 endpoint run above.

### 8.3 The CSP silently disabled the global stylesheet (accessibility regression)

- **Detected** by serving the production build locally with the SWA headers applied and checking it in headless Chrome. The console showed *"Executing inline event handler violates … script-src 'self'"*; `styles.css` stayed `media="print"`.
- **Root cause:** Angular's critical-CSS inlining loads the global stylesheet with `onload="this.media='all'"`, an inline handler that a strict CSP blocks. The Day-14 keyboard focus ring was lost: the focused link showed `outline: 1px auto rgb(16,16,16)` instead of `3px solid rgb(11,95,255)`.
- **Fix:** `optimization.styles.inlineCritical: false` (the stylesheet is 617 bytes, so it is a normal `<link>`). `script-src` stays strict, with no `'unsafe-inline'` for scripts.
- **Verified:** same probe, before and after: outline 1px auto → **3px solid #0b5fff**. Live Lighthouse Best Practices 100 (no CSP console errors).

### Incorrect assumptions caught along the way

- *"The Azure SQL login fails because a personal Microsoft account can't be an Entra admin."* That was wrong. The real cause: `az sql server ad-admin` stamped the CLI's **default** tenant (the college tenant) on the admin, not the subscription's tenant. Fixed by setting the admin with the correct `tenantId`, after the user's four checks passed.
- *"`ExceptionMiddleware`'s `Response.Clear()` strips the CORS header on a 500."* Disproved by a test (`CorsTests`): CORS adds its headers in `OnStarting`, so a browser still sees the 500 ProblemDetails. Not reported as a bug.
- My own test script assumed a `sub` claim and logout 204. The API uses `nameidentifier` and returns 200, both the existing Week-1 contract. The scripts were corrected; the API was not "fixed".

## 9. API contract breakage analysis

What the frontend depends on, and what each API change would break:

| API change | What breaks in the app | Files to update |
|---|---|---|
| **Base URL** (new host, or a custom domain for the API) | Every call fails: network error or CSP block (`connect-src`); the list shows "Cannot reach the Quotes API"; the token is not attached if the origin differs from `API_BASE_URL` | `src/environments/environment.production.ts`, `public/staticwebapp.config.json` (CSP `connect-src`); API `Cors__AllowedOrigins__*` if the frontend origin changes |
| **Endpoint paths** (e.g. `/api/v2/quotes`, `/api/auth/token`) | 404 → list error, "not found" on every detail, login looks like a failure; the interceptor still matches `<base>/api/` but not a path outside `/api/` | `quote.service.ts` (`baseUrl`), `auth/auth.service.ts` (login/logout), `core/api-base-url.ts` (`isQuotesApiUrl` if the prefix changes), `proxy.conf.json` (dev) |
| **Pagination names** (`page/size` → `pageNumber/pageSize`, or 0-based) | The API ignores unknown params and returns its default page, so paging silently shows the same data or 400s | `quote.service.ts` (`HttpParams`), `quotes/quotes.store.ts` (`PAGE_SIZE`, page maths), `quotes/quotes-page.ts` (`?page=` parsing) |
| **Array → object** (`{ items, total }`) | `QuotesStore` treats the response as `Quote[]`: `@for` gets an object, `hasNextPage` (`quotes.length === PAGE_SIZE`) is wrong, and the list shows nothing or errors. Nothing fails loudly at compile time, since the type is only asserted | `quote.service.ts` (map `r => r.items`), `quote.model.ts` (response type), `quotes/quotes.store.ts` (could use `total` for real page counts), store and page specs |
| **Quote id int → GUID** | `parseQuoteId` (`/^[1-9]\d{0,9}$/`) rejects every GUID, so every detail URL shows "not a valid quote id" without calling the API; `track quote.id` and comparisons still work | `quote.model.ts` (`id: string`), `quotes/quote-id.ts` (GUID validation), `quotes/quote-detail.ts`, `quote.service.ts` (`getQuoteById` type), the API's `{id:int}` route constraint, specs |
| **`author` / `text` renamed** | List and detail render empty text; create sends the old names → 400; server field errors map to unknown keys and are ignored, so the user gets the generic alert with no field message | `quote.model.ts` (`Quote`, `CreateQuoteRequest`), templates (`quotes-page.html`, `quote-detail.html`), `create-quote/create-quote-form.ts` (field keys and error mapping), `create-quote/quote-validators.ts` (limits) |
| **Detail status codes** (404 → 200 `null`, or 410 for deleted) | 404 drives the "not found" state; `200 null` would crash the template's quote access, and 410 would show the generic error | `quotes/quote-detail.ts` (state mapping), `core/http/api-error.ts` (`case 404`) |
| **JWT scope or claims** (`quotes.write` renamed, owner claim changed) | Purely server-side for authorization: create would get **403** ("not allowed", no retry) and delete own quote could get 403. The SPA doesn't read claims (no decode), so it needs no change unless the UI should hide actions | API policies; optionally the UI, if it gates the create form by scope |
| **Authentication behaviour** (cookie auth, different login response, shorter `expires_in`, refresh required) | `signIn` reads `access_token`, `refresh_token`, `expires_in`; renamed fields → `undefined` token → every create 401. Cookie auth would need `withCredentials` and CORS `AllowCredentials` with exact origins. The app does not auto-refresh today; after `expires_in` the session ends, and the 401 path asks the user to sign in | `auth/auth.service.ts` (`LoginResponse`, session), `auth/auth.interceptor.ts`, `auth/auth.guard.ts`, `create-quote-form.ts` (401 handling), API CORS |
| **Validation format** (ProblemDetails `errors` → `{ message }` or camel-case keys) | `toApiError` only maps `errors: { field: [...] }`; anything else becomes `bad-request` with a generic message, and field-level messages disappear | `core/http/api-error.ts` (`parseFieldErrors`), `create-quote/create-quote-form.ts` (server error → field mapping) |

Because the API_BASE_URL token and `isQuotesApiUrl` are now the single place where the origin and prefix live, a base-URL change is a one-file change plus the CSP. Path, shape and auth changes still need the services, the store and the specs updated together. The characterization tests from Day 15 and the specs added here would fail first, which is the intended early warning.

## 10. Remaining limitations

- ~~The API call does not carry a Managed Identity token~~: **resolved 2026-12-25**, see §11.
- ~~The API's `EntraJwt` scheme is configured for the college tenant~~: **resolved**; it is overridden in Azure to the subscription tenant and the new app `quotes-api-day17` (§11).

- **Lighthouse mobile ≥ 95 not confirmed** (93–99 on this laptop at normal speed, median 94; desktop 100). See §7 for what remains.
- **Custom domain pending**: no domain or DNS access was supplied. Steps are in the implementation report §8.
- **The GitHub Actions workflow is written but not active.** It needs the `AZURE_STATIC_WEB_APPS_API_TOKEN_DAY17` repository secret and a commit/push, both waiting for the user's approval. Deployments so far used the SWA CLI.
- **Cold start:** with min replicas 0 and a serverless database that auto-pauses, the first request after idle took ~74 s (it succeeded). Setting `minReplicas=1` and a longer or disabled auto-pause would fix that, but leaves the free tier.
- **403 not reproducible live** (single user who owns all data).
- The unused Entra group `quotes-sql-admins` still exists, and can be deleted on request.
- SEO 90 on both profiles: the page has no `<meta name="description">`. It was left alone (a content decision, and not part of the target).


## 11. Update 2026-12-25 (10:00 UTC): the call to the API now carries a Managed Identity token

Implemented with the user's approval (audit plan P1) and verified live.

```
Browser (Angular on SWA)
  │ HTTPS + CORS, Authorization: Bearer <user JWT>            (user authentication, unchanged)
  ▼
Gateway  quotes-gateway-day17  (Container App, system-assigned MI, YARP reverse proxy)
  │ Authorization:        Bearer <Entra token of the gateway's Managed Identity>
  │                       aud = 3edcac35-… (app registration "quotes-api-day17"), role Quotes.Gateway
  │ X-User-Authorization: Bearer <user JWT>
  ▼
Quotes API  quotes-api-day17   ManagedIdentityCallerMiddleware: no valid MI token → 401,
  │                            other caller / no role → 403; then the user policies as before
  │ the API's own MI → Azure SQL (unchanged)
  ▼
Azure SQL QuotesDb
```

| Piece | Value |
|---|---|
| App registration (subscription tenant `a5cfd5f8-…`) | `quotes-api-day17`, appId `3edcac35-862f-4b16-9dee-65a8b6a8599a`, `api://3edcac35-…`, v2 tokens, app role `Quotes.Gateway` (Application), **0 secrets, 0 certificates**, service principal with *assignment required* |
| Role assignment | the only assignee: `quotes-gateway-day17` (ManagedIdentity, objectId `10ff70b0-…`, appId `67cf52ab-a618-4fb8-9ead-9c793bdb5003`) |
| Gateway | https://quotes-gateway-day17.wonderfulfield-cabdcb26.centralindia.azurecontainerapps.io. Env: `Gateway__UpstreamAddress`, `Gateway__TokenScope=api://3edcac35-…/.default`, `Gateway__AllowedOrigins__0` = SWA. **No secrets** |
| API settings (env) | `EntraId__TenantId=a5cfd5f8-…`, `EntraId__ClientId/Audience` = the new app (no longer the college tenant), `ManagedIdentityCaller__Required=true`, `ManagedIdentityCaller__AllowedClientAppIds__0=67cf52ab-…` |
| Frontend | `environment.production.ts` → the gateway URL; CSP `connect-src 'self' https://quotes-gateway-day17…` (the API host is no longer reachable from the browser) |

Code:
- **API:** `QuotesApi/Authorization/ManagedIdentityCallerMiddleware.cs`, `Configuration/ManagedIdentityCallerOptions.cs`; `Program.cs` (separate `ManagedIdentityCaller` JwtBearer scheme, middleware before `UseAuthentication`); `OptionsServiceCollectionExtensions.cs` (startup validation).
- **Gateway:** `Day-17/QuotesGateway/QuotesGateway/{Program.cs, ManagedIdentityTokenProvider.cs, GatewayOptions.cs}`, using `ManagedIdentityCredential(ManagedIdentityId.SystemAssigned)`, so there is no client-secret path at all.

**Evidence (live, 2026-12-25):**
- **Gateway log** (claims only, token never logged; 0 token strings in its logs):
  `Managed Identity token acquired for api://3edcac35-…/.default: aud 3edcac35-…, iss https://login.microsoftonline.com/a5cfd5f8-…/v2.0, azp 67cf52ab-…, oid 10ff70b0-…, idtyp (none), roles Quotes.Gateway`
- **API log:** `Managed Identity caller accepted: client id 67cf52ab-…, object id 10ff70b0-…, tenant a5cfd5f8-…, role Quotes.Gateway.`
- **Direct calls to the API that bypass the gateway:**
  - `GET /api/quotes` with no token → **401**;
  - with a valid **user JWT only** → **401**;
  - `POST /api/auth/login` → **401**;
  - `POST /api/quotes` with user JWT + spoofed `X-User-Authorization` → **401**;
  - `/health` → 200.
- **Through the gateway:** 22/22 endpoint checks (login, list, detail, 404s, validation, create 201, delete 204 → 404, refresh, reuse 401, CORS).
- **Live browser (SWA):** 17/17 checks (16 passed, #13 403 not reproducible), all requests to the gateway host, 0 localhost, 0 tokens to other hosts.
- **Tests:**
  - API `ManagedIdentityCallerTests` 16/16. Mutation check: without the middleware, 9 of 13 fail.
  - Gateway 11/11. Without the MI header line, 2 fail.
  - Unit 151/151; auth-related integration 61/61; frontend 247/247.

**Wrong assumption caught in this step (fixed):** the middleware first required the claim `idtyp=app`. The real Managed Identity token from Azure has **no `idtyp`** (an optional claim in Entra), so the live API answered **403** to the genuine gateway. The log showed `caller 67cf52ab-… (idtyp (none)) is not an allowed Managed Identity`.
- Fix: accept `idtyp=app`, or, when `idtyp` is absent, require no `scp` and `oid == sub` (Microsoft's documented app-only check).
- New tests: the real token shape → 200; a delegated token without idtyp → 403; a subject mismatch → 403.

**Deployment mistake caught (fixed):** the first API image push failed ("Too many retries"), but the update script carried on and pointed the app at the missing tag.
- 100% of traffic moved to a revision that could not start, so the API was down for several minutes.
- Fixed by pushing the tag and creating a fresh revision.
- The deploy script now updates the app only after the push and the tag are confirmed in ACR.
