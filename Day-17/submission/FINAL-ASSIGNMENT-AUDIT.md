# Day 17 — Final assignment compliance audit

Audit date: 2026-12-25 (08:00–08:40 UTC). Method: an independent re-inspection of the source, Azure resources (Azure CLI and Microsoft Graph, read-only), the live frontend and API, and fresh test runs. Earlier reports were **not** taken as evidence. No resources, authentication, DNS or data were changed during the audit. The functional tests create one quote per run and soft-delete it again. No tokens or secrets were printed: JWTs are described by header and claim names only.

## 1. Original assignment requirements

1. Angular 21 frontend deployed on Azure Static Web Apps.
2. A custom domain.
3. Connection to the real Week-1 ASP.NET Core API.
4. **The API call carries a Managed Identity token.**
5. No stored client secret in the repository or application settings.
6. Lighthouse Performance ≥ 95.
7. A written agent brief.
8. Agent implementation output: SWA/CI configuration and Managed Identity authentication code.
9. A verification log grounded in the actual Week-1 API.
10. Loading, error and empty states verified.
11. Failed-token / 401 verified where relevant.
12. One genuine bug or incorrect assumption caught and fixed.
13. What breaks when API authentication or endpoint contracts change.

## 2. Requirement-by-requirement status

| # | Requirement | Status | Evidence / gap |
|---|---|---|---|
| 1 | Angular 21 on SWA | **COMPLETED** | SWA `quotes-ui-day17` (Free, East Asia, provider `SwaCli`). Live bundle `main-WYA2OC45.js` = the bundle a fresh build of `Day-17/quotes-ui` produces. Angular 21.2.28. Production build OK (368.69 kB initial, no warnings) |
| 2 | Custom domain | **NOT COMPLETED (BLOCKED)** | `customDomains: []`, `hostname list: []`. No domain or DNS access was supplied. The `azurestaticapps.net` hostname is not a custom domain |
| 3 | Real Week-1 API | **COMPLETED** | The 5 assignment endpoints, their routes, policies and response shapes are identical in Week-1 source `Day-5/piece1/QuotesApi` and the deployed Day-17 API (built from `Day-12/piece2`, a later version of the same API). Live: 22/22 endpoint checks |
| 4 | **API call carries a Managed Identity token** | **COMPLETED** (after the update below) | Browser → gateway `quotes-gateway-day17` → API with `Authorization: Bearer <Entra token of the gateway's system-assigned MI>` (aud = app `quotes-api-day17`, role `Quotes.Gateway`). The API rejects every other caller (direct calls with no token or a user JWT only → 401). Before the update: NOT COMPLETED (see §5)
| 5 | No stored client secret | **COMPLETED** | No client secret, app-registration secret or SQL password anywhere (repo, Angular, workflow, Container App, SQL). The only stored secret is the **JWT signing key**, a Container Apps secret (`secretref`); it is an application signing key, not a client secret. ACR pull uses a managed identity (`passwordSecretRef: ""`). See §6 |
| 6 | Lighthouse Performance ≥ 95 | **PARTIALLY COMPLETED** | Desktop 96–100 across 3 runs (meets). **Mobile 83–99 across 11 runs of the deployed build; not reliably ≥ 95** (the median of runs at normal machine speed was 94). A calibrated measurement is blocked (laptop on battery; PageSpeed Insights quota 429). See §9 |
| 7 | Agent brief | **COMPLETED** (corrected in this audit) | `agent-brief.md`. Corrected: the Week-1 lineage (Day-5 → Day-12), and that requirement 4's literal wording is not met |
| 8 | Implementation output (SWA/CI config, MI auth code) | **PARTIALLY COMPLETED** | SWA config ✓; API base-URL wiring ✓; **MI auth code ✓** (gateway `ManagedIdentityTokenProvider` + API `ManagedIdentityCallerMiddleware`); MI to SQL ✓. **CI workflow written but never run** (not pushed, no GitHub secret)
| 9 | Verification log grounded in Week-1 API | **COMPLETED** | `verification-log.md` plus this audit's fresh runs against the deployed API |
| 10 | Loading / error / empty states | **COMPLETED** | Loading "Loading quotes…" (`evidence/02-loading.png`, list response held 2.5 s); error "Cannot reach the Quotes API…" (outage **simulated** by refusing API requests in the browser); empty "No quotes on this page." (real API, page 99999) |
| 11 | Failed-token / 401 | **COMPLETED** | Wrong password → 401 + message; tampered token → `POST /api/quotes` 401 → session cleared, Sign-in offered; no token / invalid token → 401. **403 not reproducible** with the real data (one user owns all 50,001 quotes and always has `quotes.write`); covered only by automated tests |
| 12 | Genuine bug caught and fixed | **COMPLETED** | The SQL retry strategy vs the user-started transaction in `RefreshTokenService` (§11). Fix in code; failing-then-passing test; live refresh 200 / reuse 401. *Caveat:* the full integration suite passed 137/137 before the final small tweak; its rerun on the final code was stopped for low memory (unit 151/151 and the 9 relevant integration tests pass on the final code) |
| 13 | Contract breakage analysis | **COMPLETED** | §12 (frontend and backend files) |
| — | CI/CD active | **PENDING** | `.github/workflows/day17-quotes-ui-swa.yml` exists only in the working tree; the secret `AZURE_STATIC_WEB_APPS_API_TOKEN_DAY17` is not set; it has never run. Deployments were done with the SWA CLI |

**Summary (after the update): 10 completed, 2 partially completed (6 Lighthouse: mobile not reliably ≥ 95; 8 implementation output: CI workflow not yet run), 1 not completed (2 custom domain, blocked on a domain); CI/CD pending.** (Before the update: 9 completed, 2 partially completed, 2 not completed; the earlier summary line miscounted it as 8/3/2.)

## 3. Actual deployed architecture (verified)

```
Browser ──HTTPS──▶ SWA quotes-ui-day17 (Free, no identity, no linked backend)
   │
   │ HTTPS + CORS, Authorization: Bearer <HS256 JWT issued by QuotesApi>     ← user auth, NOT Managed Identity
   ▼
Container App quotes-api-day17 (thinkschool-env, 0–1 replicas, no Easy Auth)
   identities: system-assigned (principal 7f4419db-…, appId fbdd8286-…) + thinkschool-acr-identity (ACR pull)
   │
   │ Entra token for https://database.windows.net/ from the system-assigned MI   ← Managed Identity
   ▼
Azure SQL quotes-sql-prachi / QuotesDb (Entra-only; DB user [quotes-api-day17]: db_datareader + db_datawriter)
```

Other apps in `thinkschool-rg` (`quotes-api`, `quotes-api-azd`, `quotes-api-day5`) are unchanged.

## 4. Actual Week-1 endpoints and fields

Week-1 source: `Day-5/piece1/QuotesApi` (deployed as `quotes-api-azd`). Day-17 API: `Day-17/QuotesApi` (from `Day-12/piece2`).

| Endpoint | Week-1 code | Deployed Day-17 (live) |
|---|---|---|
| `POST /api/auth/login` | `{ access_token, refresh_token, expires_in }`; 401 for bad credentials | identical; `expires_in=900`; wrong password 401 |
| `GET /api/quotes?page=&size=` | plain array; `page ≥ 1`, `size 1..100` ValidationProblem ("Page must be at least 1.") | identical; 10 items, page 2 differs; `page=0` → 400 same message |
| `GET /api/quotes/{id:int}` | `Ok(quote)` / `NotFound()` | 200; 404 empty body for missing (999999999) and soft-deleted (300001) |
| `POST /api/quotes` | `RequireAuthorization("can-edit-quotes")`; 201 Created; ValidationProblem | identical; 201 + Location; 400 `{author:[…], text:[…]}`; no or invalid token 401 |
| `DELETE /api/quotes/{id:int}` | `delete-own-quote` policy; soft delete | identical; 204, then 404; no token 401 |

Fields: `id` int, `ownerId` string, `author`, `text`, `isDeleted`, `createdAt` (nullable). Internal JWT claims: `nameidentifier` (user id), `emailaddress`, `scope=quotes.write`, `iss=QuotesApi`, `aud=QuotesApiClient`, `exp`; HS256.

Differences outside the assignment (not used by the frontend): Day-17 adds `GET /api/authors/quotes` and no longer has `GET /api/collections/{id}/quotes`.

## 5. Managed Identity authentication flow (the critical question)

**A. Does the browser's request to the Quotes API carry a Managed Identity token?** **No.** Captured on the live site: `Authorization: Bearer <JWT>` with header `alg=HS256, typ=JWT`, no `kid`; claims `nameidentifier, emailaddress, scope, exp, iss=QuotesApi, aud=QuotesApiClient`; no `tid`, `oid` or `idtyp`. A Managed Identity token would be RS256-signed by Entra (`iss` = `https://sts.windows.net/<tenant>/` or `https://login.microsoftonline.com/<tenant>/v2.0`), with `tid`, `oid`, `idtyp=app` and an `aud` naming the target resource.

**B. What does it carry?** The Week-1 user JWT issued by `POST /api/auth/login`, validated by the API's `InternalJwt` scheme with the symmetric signing key.

**C. Does the Container App use Managed Identity only for Azure SQL?** For outbound authentication, yes: `Authentication=Active Directory Managed Identity` in the SQL connection string (startup log: `authentication ActiveDirectoryManagedIdentity, password set: False`). Its user-assigned identity is used only for ACR image pulls. Inbound, the API has **no** Managed Identity or Easy Auth requirement (`az containerapp auth show` → `{}`).

**D. Which identity authenticates to which resource (today)?**

| Caller → resource | Identity | Token audience |
|---|---|---|
| User's browser → Quotes API | user `test@example.com` (internal account) | `QuotesApiClient` (internal JWT) |
| Quotes API → Azure SQL | system-assigned MI `quotes-api-day17` | `https://database.windows.net/` |
| Container Apps → ACR | user-assigned MI `thinkschool-acr-identity` | ACR |

**E. Intended audience for an MI token "on the call to your API":** the Quotes API's own Entra app registration (e.g. `api://<quotes-api-app-id>`), with an app role the caller's MI is assigned. Today:
- The API already contains an `EntraJwt` scheme (Day-12) that validates Entra tokens (issuer `https://login.microsoftonline.com/{TenantId}/v2.0`, audience `ClientId`/`Audience`, permissions from `scp`/`roles` = `quotes.write`).
- **It is configured for the college tenant** `3a3cd3f3-…` and app `QuotesApi` (`e839eb72-…`) from `appsettings.json`; no env var overrides it. That app registration exists only in the college tenant: single-tenant, v2 tokens, delegated scopes `quotes.write`, `access_as_user`, **no app roles**, no secrets.
- The subscription tenant `a5cfd5f8-…`, where the Container App's MI lives, has **no app registrations**.
- So no Managed Identity in this subscription can currently obtain a token the API accepts.

**F. Can Azure Static Web Apps obtain and forward such a token?** No, not in this architecture:
- SWA static content runs in the user's browser, and a browser cannot use any Managed Identity.
- SWA's own managed identity exists only on the **Standard** plan and is used only to read authentication secrets from Key Vault. It is not available to managed functions, and is not a way to call APIs.
- Linking a Container App as an SWA backend (Standard only) adds an "Azure Static Web Apps (Linked)" identity provider to the Container App, which admits only traffic proxied through SWA. That is SWA's platform authentication, not a Managed Identity token the API validates.
- (The current SWA is Free: `identity: null`, `linkedBackends: []`.)

**G. What architecture satisfies the exact wording?** A **server-side** caller that owns a Managed Identity must make the call, and the API must require and validate that token:

```
Browser ──(user JWT)──▶ server-side gateway (Container App with system-assigned MI)
                          │ Authorization: Bearer <Entra MI token, aud = api://quotes-api-day17, role Quotes.Gateway>
                          │ X-User-Authorization: Bearer <user JWT>   (user identity for owner checks)
                          ▼
                       Quotes API: EntraJwt (MI caller, required) + InternalJwt (user, from the custom header)
                          │ MI → Azure SQL (unchanged)
```

**Verdict: requirement 4 is NOT COMPLETED as literally worded.** What is implemented, and verified (§6), is Managed Identity from the API to the database, with no stored database secret. That matches the Day-17 brief's own architecture section, but it is not "the call to your API carries a managed-identity token".

> **Resolved on 2026-12-25 (10:00 UTC):** the gateway architecture from G was implemented; see "Update 2026-12-25" at the end of this document.

## 6. Evidence of zero stored database / client secrets

| Kind | Where | Finding |
|---|---|---|
| Database password | connection string (Container App env) | `Server=tcp:quotes-sql-prachi…;Database=QuotesDb;Authentication=Active Directory Managed Identity;Encrypt=True;…`: no `User ID`, no `Password`. SQL server `azureAdOnlyAuthentication=True`, so SQL passwords are impossible |
| Managed Identity credential | Azure-managed | none stored anywhere (MI has no secret by design); no client-secret fallback in code (`DefaultAzureCredential`/`ClientSecretCredential` not used) |
| App-registration client secrets | Graph | `QuotesApi` (college tenant): `passwordCredentials: 0`, `keyCredentials: 0`; subscription tenant has no app registrations |
| JWT signing key | Container App secret `jwt-signing-key` → `Jwt__SigningKey=secretref:…` | a legitimate secret the internal JWT needs; not in the repo or Angular |
| SWA deployment token | GitHub secret reference only in the workflow | not in any file; used during CLI deploys only as a transient env var |
| Angular | `environment*.ts` | only `apiBaseUrl` (public URL) |
| Logs | last 300 container log lines | 0 matches for bearer tokens, `access_token` values or `Password=` |
| Repo scan | `Day-17/**` + workflow | only a deliberate fake `apiKey=super-secret-value` in a redaction test and integrity hashes in `package-lock.json` |

## 7. SWA and CI/CD implementation

- **SWA** (verified live):
  - SPA fallback: `/quotes`, `/quotes/300002`, `/login` and unknown paths → `index.html` 200.
  - Headers: CSP, `X-Content-Type-Options`, `X-Frame-Options`, `Referrer-Policy`, `Permissions-Policy`, HSTS.
  - CSP `connect-src 'self' https://quotes-api-day17…azurecontainerapps.io`: only the API origin.
  - Hashed assets `immutable`; no `localhost` in the bundles or in any browser request.
- **CORS** (live): the SWA origin is allowed; preflight 204 with `GET,POST,DELETE` / `Authorization,Content-Type`; `https://evil.example` gets no ACAO.
- **CI/CD:** the workflow targets `Day-17/quotes-ui`, Node 22, `npm ci`, `ng test` (jsdom, no browser needed), `ng build`, uploads `Day-17/quotes-ui/dist/quotes-ui/browser` with `Azure/static-web-apps-deploy@v1`, `skip_app_build: true`; token from `secrets.AZURE_STATIC_WEB_APPS_API_TOKEN_DAY17`.
  - **Not run**: the file and `Day-17/` are untracked and pushed to neither remote (`origin` = PRACHI-V-A/Thinkbridge-Thinkschool, `organization` = thinkbridge-rnd/Thinkschool-prachiAdhalage), and the secret is not set.
  - Its success is therefore unproven. Status **PENDING**.

## 8. Custom domain status

**NOT COMPLETED. Blocked on a domain and DNS access from the user.** Nothing was configured; no DNS was changed. Steps are in the implementation report §8 (CNAME or TXT validation, managed certificate, add the origin to `Cors__AllowedOrigins__1`, re-test).

## 9. Lighthouse results

Live URL `https://yellow-ocean-0cb9c9a00.5.azurestaticapps.net/` (lands on `/login?returnUrl=%2Fquotes`), Lighthouse 12.8.2, headless Chrome, default simulated throttling. Mobile: Moto G Power, 4× CPU, slow 4G. Desktop: `--preset=desktop`. Host: i5-1135G7 laptop.

| When (UTC) | Profile | Perf | A11y | BP | SEO | FCP | LCP | TBT | SI | Host benchmark | Power |
|---|---|---|---|---|---|---|---|---|---|---|---|
| 12-24 20:5x | mobile | 93 | 100 | 100 | 90 | 1.4 s | 1.4 s | 330 ms | 1.9 s | normal | AC/unknown |
| 12-24 20:5x | desktop | 100 | 100 | 100 | 90 | 0.4 s | 0.4 s | 40 ms | 0.7 s | normal | |
| 12-24 (3 runs) | mobile (perf only) | 99, 93, 95 | | | | | | 130–320 ms | | 1230–1694 | |
| 12-25 08:20 | mobile | 85 | 100 | 100 | 90 | 1.9 s | 1.9 s | 350 ms | 5.6 s | 1497 | battery |
| 12-25 08:20 | mobile | 83 | 100 | 100 | 90 | 1.8 s | 1.8 s | 470 ms | 4.8 s | 508 | battery |
| 12-25 08:21 | mobile | 88 | 100 | 100 | 90 | 1.5 s | 1.5 s | 440 ms | 3.4 s | 589 | battery |
| 12-25 08:21 | desktop | 96 | 100 | 100 | 90 | 0.4 s | 0.4 s | 80 ms | 1.8 s | 544 | battery |
| 12-25 08:22 | desktop | 99 | 100 | 100 | 90 | 0.4 s | 0.4 s | 70 ms | 1.2 s | 592 | battery |

Reports: `evidence/lighthouse-*.report.*` and `evidence/audit-lighthouse-*.report.*`.

**Causes (measured, not guessed):**
- **Framework startup (main cause of TBT).** One 300–450 ms long task in the Angular chunk. A CPU profile mapped through source maps gives `@angular/core` 388 ms, `@angular/router` 206 ms, `rxjs` 116 ms, forms 58 ms; **app code 25 ms**.
- **Network latency.** The SWA is served from East Asia; RTT 120–140 ms. In run 08:20 the document's server latency was 450 ms and CSS/JS finished at ~3.1 s, which pushed SI to 5.6 s.
- **Host CPU.** On battery the benchmark falls to ~500–600, inflating the simulated 4× CPU cost.
- **Not infrastructure sleep:** the landing page makes no API call, and SWA static hosting does not sleep.
- Already tried and reverted (no measurable gain): lazy `QuotesPage`, blocking initial navigation; and the redirect chain and view transitions were ruled out.

## 10. Functional verification results (fresh, 2026-12-25)

Deployed API (`verify-api.cjs`): **22/22**. Cold start 80.9 s, then 200 (DB auto-resume + retry).

Live browser (`browser-checklist.cjs` + `probe-loading.cjs`):

| Check | Result |
|---|---|
| Initial loading state | ✓ "Loading quotes…" |
| Successful list | ✓ 10 quotes from `https://quotes-api-day17…/api/quotes?page=1&size=10`, Authorization sent |
| Empty list | ✓ page 99999 → `[]` → "No quotes on this page."; search no-match message |
| API unavailable | ✓ simulated: error + Retry recovers |
| Login success / failure | ✓ 200 + header / 401 + "Email or password is incorrect." |
| Missing / invalid token, 401 | ✓ tampered token → 401 → session cleared + Sign in; API without token 401 |
| 403 | **Not reproducible** with the real data (single owner, scope always granted) |
| Detail | ✓ `/quotes/300013` (lazy chunk) 200 |
| Invalid id | ✓ `/quotes/abc` client message (no call); 999999999 → 404 message; soft-deleted 300001 → not found |
| Search / pagination | ✓ "1 of 10 … match "Patience"" / page 2 via `?page=2` |
| Create / validation | ✓ 201 with JWT / client messages + API 400 field messages |
| Delete + soft delete | ✓ API: 204, then 404 (the UI has no delete control; checked through the API, and created quotes are cleaned up) |
| Logout | ✓ logout 200, signed out, protected route → `/login?returnUrl=…` |
| Network | 39 API requests, all to the API host; 0 localhost; 0 Authorization headers to other hosts |

## 11. Genuine bug caught and fixed (verified in code)

**EF Core retry strategy vs the user-started transaction in refresh-token rotation.**

1. **Original behaviour.** After enabling `EnableRetryOnFailure` for Azure SQL serverless (`QuoteExtensions.UseQuotesSqlServer`), `RefreshTokenService.RotateAsync` still called `BeginTransactionAsync(Serializable)` directly.
2. **Why it was wrong.** EF Core's `SqlServerRetryingExecutionStrategy` rejects user-initiated transactions, so every `POST /api/auth/refresh` would throw → 500 in Azure.
3. **Reproduced.** By `QuotesApi.Tests/SqlServerRetryStrategyTests.cs` (real SQL Server, production options): it failed with "The configured execution strategy 'SqlServerRetryingExecutionStrategy' does not support user-initiated transactions". Existing tests missed it because their factory configured SQL Server without retries.
4. **Root cause.** A retrying strategy must own the whole replayable unit of work.
5. **Fix.** `RefreshTokenService.cs` lines 86–93: `CreateExecutionStrategy().ExecuteAsync(...)` wraps the whole rotation, and the change tracker is cleared only before a retry. (A first version cleared it on every attempt; the unit test `RotateAsync_WithExpiredToken_RevokesAndReturnsNoUser` caught that.)
6. **Evidence.** The new test passes; unit 151/151; refresh-related integration 9/9. **Live today:** refresh → 200 with a new pair; reusing the old token → 401.

Other verified fixes: Alpine → `noble-chiseled-extra` (SqlClient refused globalization-invariant mode; `QuotesApi.csproj`); CSP vs critical-CSS `onload` (`angular.json` `inlineCritical: false`). Incorrect assumption corrected: the SQL Entra admin was stamped with the CLI's default tenant, not the subscription tenant.

## 12. API contract breakage analysis

| Change | Frontend files | Backend files | Effect |
|---|---|---|---|
| Hostname / base URL | `src/environments/environment.production.ts`, `public/staticwebapp.config.json` (CSP) | Container App ingress; `Cors__AllowedOrigins__*` if the SPA origin changes | all calls fail (network/CSP); the token is not attached if the origin no longer matches `API_BASE_URL` |
| Endpoint paths | `quote.service.ts`, `auth/auth.service.ts`, `core/api-base-url.ts` (`/api/` prefix), `proxy.conf.json` | `QuoteExtensions.cs`, `Auth/AuthExtensions.cs` | 404 → list error, every detail "not found", login fails |
| Pagination names | `quote.service.ts`, `quotes/quotes.store.ts` (`PAGE_SIZE`, `hasNextPage`), `quotes/quotes-page.ts` | `QuoteExtensions.cs` (GET `/api/quotes` binding + validation) | defaults are silently used, so the same page repeats, or 400 |
| Array → object | `quote.service.ts`, `quote.model.ts`, `quotes/quotes.store.ts` | `QuoteExtensions.cs`, repository | list renders nothing; `hasNextPage` wrong (no compile error: the type is only asserted) |
| int → GUID id | `quote.model.ts`, `quotes/quote-id.ts` (regex), `quotes/quote-detail.ts`, `quote.service.ts` | `Models/Quote`, `{id:int}` routes, migrations, `DeleteOwnQuoteHandler` | every detail URL "not a valid quote id" without an API call |
| `author` / `text` renamed | `quote.model.ts`, `quotes-page.html`, `quote-detail.html`, `create-quote/create-quote-form.ts`, `quote-validators.ts` | DTOs / `Quote.Create` validation | empty text; create 400; field errors are dropped (unknown keys) |
| JWT scope / claims | none (the SPA never decodes the JWT) | `Authorization/QuotesPermissions.cs`, `Program.cs` policies, `JwtTokenService.cs`, `DeleteOwnQuoteHandler` | create → 403 "not allowed"; delete own quote → 403 |
| Auth behaviour (login fields, cookies, expiry, **adding a required MI/gateway token**) | `auth/auth.service.ts` (`LoginResponse`), `auth/auth.interceptor.ts`, `auth/auth.guard.ts`, `create-quote-form.ts` (401 path); for a gateway: `environment.production.ts` + CSP | `Program.cs` schemes and policies, `appsettings.json` `EntraId`, CORS | renamed fields → undefined token → 401 everywhere; requiring an MI token without a gateway → **every protected call 401 from the browser** |
| Status codes (404 → 200 null / 410) | `quotes/quote-detail.ts`, `core/http/api-error.ts` | `QuoteExtensions.cs` | null crashes the detail view; 410 shows a generic error |
| Validation format | `core/http/api-error.ts` (`parseFieldErrors`), `create-quote-form.ts` | `Results.ValidationProblem` calls, `ExceptionMiddleware` | field messages disappear; generic "bad request" |

## 13. Remaining blockers

1. ~~Requirement 4 (MI token on the API call)~~: **done**, see the update section below.
2. **Custom domain:** needs a domain and DNS access.
3. **Lighthouse mobile:** needs a calibrated measurement (AC power or https://pagespeed.web.dev) and, if still < 95, an approved code change (§14 P3).
4. **CI/CD:** needs the GitHub secret and an approved commit/push.
5. **Full integration suite on the final code:** needs a rerun when memory allows.

## 14. Exact steps to reach full completion (prioritised, nothing done without approval)

**P1. Managed Identity token on the API call (requirement 4).** This is the smallest secure change.

1. In the **subscription tenant** (`a5cfd5f8-…`), create app registration `quotes-api-day17` (**no secret, no certificate**):
   - identifier URI `api://<appId>`;
   - `api.requestedAccessTokenVersion = 2` (the API's scheme selector expects the v2 issuer);
   - app role `Quotes.Gateway` (allowed member type: Application).
2. Create Container App `quotes-gateway-day17` in `thinkschool-env` (system-assigned MI, 0–1 replicas). It is a small YARP reverse proxy that:
   - gets a token with `ManagedIdentityCredential().GetToken("api://<appId>/.default")` (cached);
   - sends it as `Authorization: Bearer`;
   - moves the browser's user JWT to `X-User-Authorization`;
   - handles CORS for the SWA origin.
3. Assign the gateway MI to the `Quotes.Gateway` role (Graph `appRoleAssignedTo`).
4. Quotes API:
   - set `EntraId__TenantId=a5cfd5f8-…`, `EntraId__ClientId/Audience` to the new app;
   - add a fallback policy requiring an `EntraJwt` principal with role `Quotes.Gateway` (and `azp`/`appid` = the gateway MI);
   - read the user JWT for `InternalJwt` from `X-User-Authorization` (`JwtBearerEvents.OnMessageReceived`);
   - keep the existing user policies unchanged;
   - optionally switch the API ingress to **internal**, so only the gateway can reach it.
5. Frontend: `apiBaseUrl` → the gateway URL; CSP `connect-src` → the gateway. The interceptor logic is unchanged.
6. Tests: an API test that rejects calls without the MI token (401), accepts an MI token with the role, and rejects a token without the role (403). Live evidence: the API log shows the Entra caller `azp` = the gateway MI appId; requests straight to the API without the gateway get 401.

*Cost:* one more consumption Container App (scales to zero, free grant). SWA stays Free.

*Alternative to confirm with the instructor:* if "managed-identity token" was meant as API → Azure SQL (the brief's own architecture), requirement 4 is already met with the evidence in §5/§6.

**P2. Custom domain.** Once a domain is supplied: CNAME (subdomain) or TXT + ALIAS (apex) → `az staticwebapp hostname set` → wait for `Ready` and the managed certificate → `Cors__AllowedOrigins__1` (on the gateway after P1) → re-run the browser checklist on the domain.

**P3. Lighthouse mobile.**
1. Re-measure on AC power and on PageSpeed Insights (5 runs each, record the median).
2. If still < 95, the targeted lever is the measured startup cost: prerender `/login` at build time (`@angular/ssr`, `outputMode: 'static'`) with incremental hydration, so the router and forms code is not evaluated before the first interaction. Then measure again.
3. A favicon optimisation (15 kB) and a meta description (SEO 90 → 100) are cheap extras.

**P4. CI/CD.** Add the repository secret `AZURE_STATIC_WEB_APPS_API_TOKEN_DAY17` on the remote that will run it, commit and push (with approval), and confirm a green run and a deployment.

**P5. Re-run the full integration suite** on the final API code and record the result.


## Update 2026-12-25 (10:00 UTC): the call to the API now carries a Managed Identity token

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
