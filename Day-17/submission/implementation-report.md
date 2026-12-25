# Day 17 — Implementation report

Nothing was committed or pushed. Every change is in the working tree under `Day-17/` plus one new workflow file, `.github/workflows/day17-quotes-ui-swa.yml`.

## 1. Architecture

```
                        ┌───────────────────────────────────────────────┐
 Browser ── HTTPS ──▶   │ Azure Static Web Apps  quotes-ui-day17 (Free)  │  static files + headers/CSP
    │                   └───────────────────────────────────────────────┘
    │ HTTPS (CORS), Bearer JWT only to the API origin
    ▼
 ┌──────────────────────────────────────────────────────────────────────┐
 │ Azure Container Apps  quotes-api-day17  (env thinkschool-env, 0–1)    │
 │  image thinkschoolacr6357.azurecr.io/quotes-api-day17:day17-202612250215 │
 │  system-assigned MI ──────────────┐   ACR pull: thinkschool-acr-identity │
 └───────────────────────────────────┼──────────────────────────────────┘
                                     │ Entra token (MI), TLS 1.2
                                     ▼
 Azure SQL  quotes-sql-prachi / QuotesDb  (Entra-only, serverless free offer)
```

Existing deployments were left as they were: `quotes-api`, `quotes-api-azd`, `quotes-api-day5` in `thinkschool-rg`, and everything in `thinkschool-tejas-rg`.

### Azure resources created (approved by the user)

| Resource | Settings |
|---|---|
| Providers `Microsoft.Sql`, `Microsoft.Web` | registered |
| SQL server `quotes-sql-prachi` (centralindia) | Entra-only auth, TLS 1.2, Entra admin = subscription owner (tenant `a5cfd5f8-…`) |
| SQL database `QuotesDb` | GP_S_Gen5_2 serverless, `useFreeLimit=true`, `freeLimitExhaustionBehavior=AutoPause`, auto-pause 60 min |
| Firewall | `AllowAllWindowsAzureIps` (0.0.0.0) for Container Apps; the temporary `temp-migration-client` rule was **deleted** after the migration |
| Container App `quotes-api-day17` | system-assigned + existing user-assigned ACR-pull identity, external ingress :8080, 0.5 CPU / 1 GiB, min 0 / max 1, single revision mode |
| Static Web App `quotes-ui-day17` | Free, East Asia (SWA isn't offered in Central India) |
| Entra group `quotes-sql-admins` | created during the tenant investigation; **not used** now (the admin is the user directly). It can be deleted on request. |

## 2. Azure SQL configuration and data migration

- Schema: an idempotent script generated from the existing SQL Server EF migrations (`QuotesApi.Tests/SqlServerMigrations`), applied as the Entra admin. All 3 migrations are recorded in `__EFMigrationsHistory`.
- Data: copied from `QuotesDb_Day11_Fix` with `SqlBulkCopy` (KeepIdentity). Copied: Users 1, Quotes 50,001 (2 soft-deleted), Collections 1, CollectionItem 2. RefreshTokens were deliberately **not** copied (old sessions are not carried over).
- Checks: identical row counts; sample rows 300001–300003 and 350001 identical; `CHECKSUM_AGG` over Quotes identical on both sides (‑1399619906); all indexes present; identity seed continues at 350001.
- The source database is unchanged (read-only access). The original Day-5 SQLite deployments were not touched.

## 3. Managed Identity wiring

**Connection string** (a Container App env var with no secret, visible in plain configuration):

```
Server=tcp:quotes-sql-prachi.database.windows.net,1433;Database=QuotesDb;
Authentication=Active Directory Managed Identity;Encrypt=True;TrustServerCertificate=False;Connect Timeout=60
```

No code was needed for token acquisition: `Microsoft.Data.SqlClient` 6.1 implements `Active Directory Managed Identity` itself through Azure.Identity.

**Database user** (run as the Entra admin):

```sql
CREATE USER [quotes-api-day17] WITH SID = <appId fbdd8286-… as varbinary(16)>, TYPE = E;
ALTER ROLE db_datareader ADD MEMBER [quotes-api-day17];
ALTER ROLE db_datawriter ADD MEMBER [quotes-api-day17];
```

**Local development is unchanged.** `appsettings.json` keeps SQLite (`Data Source=quotes.db`), and `Database:Provider=SqlServer` with a local SQL login still works against Docker. Azure-only values come from Container App env vars.

## 4. API changes (`Day-17/QuotesApi`)

| File | Change | Why |
|---|---|---|
| `QuotesApi/Program.cs` | `AddCors` default policy from `Cors:AllowedOrigins`; methods GET/POST/DELETE; headers Authorization/Content-Type; `app.UseCors()` before authentication | The SPA is now on another origin; preflight must not need a token |
| `QuotesApi/QuoteExtensions.cs` | New `UseQuotesSqlServer()` with `EnableRetryOnFailure(6, 10 s)`; startup log shows server, database, **authentication mode and "password set: bool"** (never the connection string) | Serverless Azure SQL resumes from auto-pause with transient error 40613; the log line is the MI evidence |
| `QuotesApi/Auth/RefreshTokenService.cs` | Rotation (with its own Serializable transaction) runs inside `Database.CreateExecutionStrategy().ExecuteAsync(...)`; the change tracker is cleared only before a retry | **Bug fix**, see the verification log §8: with the retry strategy, every `/api/auth/refresh` threw |
| `QuotesApi/QuotesApi.csproj` | Container base image `aspnet:10.0-alpine` → `aspnet:10.0-noble-chiseled-extra` | **Bug fix**: Alpine runs in globalization-invariant mode, which SqlClient refuses, so every database call returned 500 in Azure |
| `QuotesApi.Tests/CorsTests.cs` (new) | 4 tests: allowed origin, other origin, preflight without token, CORS header kept on a 500 | |
| `QuotesApi.Tests/SqlServerRetryStrategyTests.cs` (new) | Real SQL Server (Testcontainers) with the production `UseQuotesSqlServer` options: create → rotate → reuse detection | Fails before the RefreshTokenService fix, passes after |

JWT authentication, the `can-edit-quotes` and `delete-own-quote` policies, validation and ProblemDetails are unchanged. Note (audit): the inherited `EntraJwt` scheme still points at the college tenant `3a3cd3f3-…` / app `e839eb72-…` from `appsettings.json`; no Managed Identity token is required on calls to the API (FINAL-ASSIGNMENT-AUDIT.md §5).

**API deployment.** `dotnet publish -t:PublishContainer` pushed to `thinkschoolacr6357`. The app was created with:

- `ASPNETCORE_ENVIRONMENT=Production`, `Database__Provider=SqlServer`, `ConnectionStrings__QuotesDbSqlServer` (above), `Cors__AllowedOrigins__0=https://yellow-ocean-0cb9c9a00.5.azurestaticapps.net`;
- `Jwt__SigningKey=secretref:jwt-signing-key`, a random 64-byte key generated in the shell, passed straight to a Container Apps secret, never printed or stored in a file.

## 5. Frontend changes (`Day-17/quotes-ui`)

| File | Change |
|---|---|
| `src/environments/environment.ts` (new) | `apiBaseUrl: ''`: development keeps relative `/api/...` and the dev-server proxy (`proxy.conf.json`) |
| `src/environments/environment.production.ts` (new) | `apiBaseUrl: 'https://quotes-api-day17…azurecontainerapps.io'`: a public URL, no secrets |
| `angular.json` | production `fileReplacements` for the environment; `optimization.styles.inlineCritical: false` (CSP bug fix, verification log §8.3) |
| `src/app/core/api-base-url.ts` (new) | `API_BASE_URL` InjectionToken (from the environment, trailing slash removed) and `isQuotesApiUrl(url, base)` = `url.startsWith(base + '/api/')` |
| `src/app/quote.service.ts` | `baseUrl = ${API_BASE_URL}/api/quotes` |
| `src/app/auth/auth.service.ts` | login and logout use `${API_BASE_URL}/api/auth/...` |
| `src/app/auth/auth.interceptor.ts` | was `req.url.startsWith('/api/')`; now `isQuotesApiUrl(req.url, inject(API_BASE_URL))`. The JWT reaches the absolute API URL in production and never goes to other hosts, look-alike hosts (`…azurecontainerapps.io.evil.com`), protocol-relative URLs or, in production, relative `/api` URLs |
| `src/app/core/api-base-url.spec.ts` (new) | 7 tests, including production-base tests for QuoteService, AuthService and the interceptor. With the old `startsWith('/api/')` check put back, 2 of them fail (mutation check), so they guard the absolute-URL case |
| `public/staticwebapp.config.json` (new) | see §6 |

State management (`QuotesStore`), routing, the guard, the lazy detail route, components and templates are **unchanged**. Two performance experiments were tried, measured and **reverted** because they brought no measurable gain (verification log §7): a lazy `QuotesPage`, and `withEnabledBlockingInitialNavigation()`.

## 6. SWA configuration: `Day-17/quotes-ui/public/staticwebapp.config.json`

- `navigationFallback` → `/index.html` (deep links such as `/quotes/300002` and `/quotes?page=2` work on reload); static assets excluded.
- `responseOverrides.404` → `/index.html`, so the Angular `**` route renders its own not-found page.
- Caching: `index.html` `no-cache`; hashed `*.js` and `*.css` `public, max-age=31536000, immutable`.
- `globalHeaders`:
  - `Content-Security-Policy: default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self'; connect-src 'self' https://quotes-api-day17.wonderfulfield-cabdcb26.centralindia.azurecontainerapps.io; object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'`
    (`style-src 'unsafe-inline'` is needed for the style attributes Angular sets at runtime; scripts stay strict.)
  - `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Referrer-Policy: strict-origin-when-cross-origin`, `Permissions-Policy: camera=(), microphone=(), geolocation=()`, `Strict-Transport-Security: max-age=31536000; includeSubDomains`.

The file sits in `public/`, so `ng build` copies it to `dist/quotes-ui/browser/` (checked).

## 7. CI/CD: `.github/workflows/day17-quotes-ui-swa.yml` (created, not committed)

- Triggers: push to `main` or a PR touching `Day-17/quotes-ui/**`, plus `workflow_dispatch`. A closed PR tears down its preview environment.
- Job: checkout → Node 22 with npm cache (`Day-17/quotes-ui/package-lock.json`) → `npm ci` → `ng test --watch=false` → `ng build` (production) → `Azure/static-web-apps-deploy@v1` with `action: upload`, `app_location: Day-17/quotes-ui/dist/quotes-ui/browser`, `skip_app_build: true`.
- Credential: `secrets.AZURE_STATIC_WEB_APPS_API_TOKEN_DAY17`. **This secret still has to be added to the GitHub repository** (Settings → Secrets → Actions; value from `az staticwebapp secrets list -n quotes-ui-day17 -g thinkschool-rg`).
  - It is the SWA **deployment token**. It only permits uploading static files to this one Static Web App. It is unrelated to Managed Identity, which is the API's identity to Azure SQL, and gives no access to the database or the API.
- `permissions: contents: read, pull-requests: write` (only so SWA can post the preview URL).
- `gh` is not installed and nothing was pushed, so the deployments so far used the **SWA CLI** (`swa deploy … --env production`). The token was only ever an environment variable for that one command (not printed, not saved, `--no-use-keychain`).

## 8. Custom domain: pending

No domain or DNS access was supplied, so nothing was configured and no DNS was changed. When a domain is available:

1. **Subdomain** (e.g. `quotes.example.com`): add a `CNAME quotes → yellow-ocean-0cb9c9a00.5.azurestaticapps.net`, then `az staticwebapp hostname set -n quotes-ui-day17 -g thinkschool-rg --hostname quotes.example.com`. Validation is by CNAME.
   **Apex** (`example.com`): `az staticwebapp hostname set … --validation-method dns-txt`, then add the TXT record it returns (`_dnsauth`) and an ALIAS/ANAME (or A record) to the SWA.
2. Wait for validation (`az staticwebapp hostname show …` → `Ready`). SWA then issues and renews a free managed TLS certificate automatically.
3. Add the domain to the API's CORS: `az containerapp update -n quotes-api-day17 -g thinkschool-rg --set-env-vars Cors__AllowedOrigins__1=https://quotes.example.com`. The CSP needs no change, since `connect-src` lists the API, not the frontend.
4. Verify: `nslookup`, `curl -I https://quotes.example.com` (certificate and security headers), then repeat the browser checklist on the new origin (login, list, create = CORS working).


## 9. Update 2026-12-25 (10:00 UTC): the call to the API now carries a Managed Identity token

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
