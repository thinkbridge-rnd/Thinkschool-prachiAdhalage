# Day 17 — Agent brief

## Assignment objective

Deploy the Angular 21 quotes frontend to **Azure Static Web Apps** and connect it to the **real Week-1 ASP.NET Core Quotes API**. The API must read and write **Azure SQL Database** through the Container App's **system-assigned Managed Identity**. No database password or client secret may be stored anywhere. The target is **Lighthouse Performance ≥ 95**. A custom domain was requested, subject to the user supplying one with DNS access.

Required output: this brief, the implementation (SWA config, CI/CD, auth wiring), a verification log, one genuine bug caught and fixed, and an analysis of what breaks if the API's authentication or contract changes.

## Sources

| Part | Source of truth | Day-17 copy |
|---|---|---|
| Frontend | `Day-16/piece2/quotes-ui` (Angular 21, Signals, `QuotesStore`, lazy detail route, guard, interceptors) | `Day-17/quotes-ui` |
| API | `Day-12/piece2/{QuotesApi, QuotesApi.Tests, Quotes.Tests.Unit}`, a later version of the Week-1 API `Day-5/piece1/QuotesApi` (the five assignment endpoints, policies and response shapes are identical in both: see FINAL-ASSIGNMENT-AUDIT.md §4), including its uncommitted working-tree changes | `Day-17/QuotesApi` |
| Data | Docker `day8-sql`, database `QuotesDb_Day11_Fix` (3 SQL Server migrations; 50,001 quotes, 2 soft-deleted; user `test@example.com`) | Azure SQL `QuotesDb` |

The copies leave out `node_modules`, `bin`, `obj`, `.angular`, `dist` and local database files. Day-12 and Day-16 were not modified.

## Target URLs

| | URL |
|---|---|
| Frontend (SWA, Free, East Asia) | https://yellow-ocean-0cb9c9a00.5.azurestaticapps.net |
| API (Container App `quotes-api-day17`, Central India) | https://quotes-api-day17.wonderfulfield-cabdcb26.centralindia.azurecontainerapps.io |
| Database | `quotes-sql-prachi.database.windows.net` / `QuotesDb` (serverless GP_S_Gen5_2, free offer) |
| Custom domain | **Pending.** No domain or DNS access was supplied, and none was invented. |

## Actual Week-1 endpoints and fields (verified against the deployed API)

| Endpoint | Auth | Response |
|---|---|---|
| `POST /api/auth/login` `{ email, password }` | none | 200 `{ access_token, refresh_token, expires_in }` (900 s); 400 for blank fields; 401 for wrong credentials (no body) |
| `POST /api/auth/refresh` `{ refreshToken }` | none | 200 new token pair; 401 for unknown, expired or reused tokens (reuse revokes the whole token family) |
| `POST /api/auth/logout` `{ refreshToken }` | none | 200 |
| `GET /api/quotes?page=&size=` | none | 200 **plain JSON array** (no envelope, no total); `page ≥ 1`, `size 1..100`, otherwise 400 ValidationProblemDetails |
| `GET /api/quotes/{id}` (int) | none | 200 quote; **404 with no body** if missing or soft-deleted |
| `POST /api/quotes` `{ author, text }` | JWT, policy `can-edit-quotes` (scope `quotes.write`) | 201 + `Location`; 400 ValidationProblemDetails `{ errors: { author: [...], text: [...] } }`; 401 without a valid token |
| `DELETE /api/quotes/{id}` | JWT, policy `delete-own-quote` (owner = `nameidentifier` claim) | 204 (soft delete), 401, 403 (not the owner), 404 |

Quote fields: `id` (int), `ownerId` (string), `author`, `text`, `isDeleted`, `createdAt` (UTC ISO string or null).

JWT claims: `http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier` (user id), `.../emailaddress`, `scope=quotes.write`, `iss=QuotesApi`, `aud=QuotesApiClient`, `exp`.

## Authentication model: two separate layers

```
Browser (Angular on SWA)
   │  HTTPS + "Authorization: Bearer <user JWT>"   ← user authentication (JWT issued by the API)
   ▼
QuotesApi on Azure Container Apps
   │  TDS/TLS + Entra access token for the app's own identity   ← Managed Identity
   ▼
Azure SQL Database (Entra-only authentication)
```

- **User → API:** the existing JWT login. It is unchanged and not weakened. The SPA keeps the access token in memory and in sessionStorage, and sends it only to the API origin.
- **API → Azure SQL:** the Container App's **system-assigned Managed Identity**. The connection string says `Authentication=Active Directory Managed Identity` and holds no user name, password or secret. The token is obtained inside Azure by `Microsoft.Data.SqlClient`.
- The browser **cannot** use the Container App's Managed Identity, and nothing here claims it does. Managed Identity is server-side only.

## Managed Identity requirement

> **Audit correction (2026-12-25):** the assignment says *"the call to your API carries a managed-identity token"*. What is implemented is Managed Identity from the **API to Azure SQL**. The browser-to-API call carries the API's own HS256 user JWT, **not** a Managed Identity token, so that literal requirement is **not met**. See FINAL-ASSIGNMENT-AUDIT.md §5 for the analysis and the proposed gateway architecture.
>
> **Update (2026-12-25, 10:00 UTC):** implemented. The browser now calls the gateway `quotes-gateway-day17`. The gateway calls the API with an Entra token from **its own system-assigned Managed Identity** (audience = app registration `quotes-api-day17`, role `Quotes.Gateway`, no secret), and the API rejects any call without it. Gateway: https://quotes-gateway-day17.wonderfulfield-cabdcb26.centralindia.azurecontainerapps.io. Details: verification-log.md §11.

- System-assigned identity on `quotes-api-day17` (principal `7f4419db-…`, appId `fbdd8286-…`).
- Azure SQL: Entra-only authentication; the Entra admin is the subscription owner, in the subscription's own tenant.
- A contained database user `[quotes-api-day17]` created `WITH SID = <appId>, TYPE = E`, member of `db_datareader` and `db_datawriter` only (least privilege: no DDL, no user management, not db_owner).
- No client secret, no app registration, and no SQL login or password anywhere (repo, app settings, GitHub).
- The JWT signing key is a different kind of secret. It is stored as a Container Apps secret (`secretref`), never in the repo, and has nothing to do with Managed Identity.
