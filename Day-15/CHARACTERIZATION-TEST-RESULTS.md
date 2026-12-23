# Day 15: Characterization tests for the Week-1 Quotes API

**API under test:** `Day-12/piece2/QuotesApi`, unchanged. The tests reference the project, so the code
under test is its current working tree.
**Tests:** `Day-15/QuotesApi.CharacterizationTests/` (`QuotesCharacterizationTests.cs`, `QuotesApiFactory.cs`).
**Run:** 2026-12-23. **Result: 5 of 5 passed.**

## How the API is exercised

- **Same stack as Day-12's integration tests:** xUnit 2.9.3 + `Microsoft.AspNetCore.Mvc.Testing` 10.0.0, same
  versions, no new libraries.
- **Real application:** `WebApplicationFactory<Program>` starts the API's own `Program.cs`, with its real routing,
  JWT auth, `can-edit-quotes` policy, `QuoteRequestValidator`, `Quote.Create`, EF Core and SQLite migrations.
- **HTTP only:** the tests send `HttpClient` requests through the in-memory TestServer. No endpoint, service or
  repository is mocked or replaced.
- **Authentication is real:** `POST /api/auth/login` with the seed user that the API itself creates in
  Development (`test@example.com` / `TestPassword123!`). The returned `access_token` is sent as `Bearer`.
- **Isolated database:** each test gets a new temporary SQLite file (`%TEMP%\quotes-characterization-<guid>.db`),
  which is deleted afterwards. `Day-12/.../quotes.db` is not used.
- **Settings overridden for the tests only:**
  - `Jwt:SigningKey` is set to a fake test key (the real one lives in User Secrets).
  - The Azure Monitor and OTLP exporters are turned off.

**Command:**
```
cd Day-15
dotnet test QuotesApi.CharacterizationTests --artifacts-path <outside-the-repo> --logger "console;verbosity=detailed"
```

## Endpoints tested

| Endpoint | Auth | Why |
|---|---|---|
| `GET /api/quotes?page=1&size=10` | none (anonymous) | required |
| `POST /api/quotes` | Bearer (policy `can-edit-quotes`) | required (400 contract) and used to create test data |
| `POST /api/auth/login` | none | only to get a real token; its body is not characterized |

No other quote endpoint (`GET /api/quotes/{id}`, `DELETE /api/quotes/{id}`) was needed.

## 1. `GET /api/quotes?page=1&size=10`

**Setup:** sign in, then `POST /api/quotes` with:
```json
{"author":"Ada Lovelace","text":"That brain of mine is something more than merely mortal."}
```
It returned **201 Created**, `application/json; charset=utf-8`, with the same object as below.

**Request:** `GET /api/quotes?page=1&size=10` (no token)
**Actual response:** **200 OK**, `Content-Type: application/json; charset=utf-8`
```json
[{"id":1,"ownerId":"1","author":"Ada Lovelace","text":"That brain of mine is something more than merely mortal.","isDeleted":false,"createdAt":"2026-12-23T10:48:22.0564598Z"}]
```

**Shape (asserted):** a bare JSON **array**, with no paging envelope. Each element is an object:

| Property | JSON type | Note |
|---|---|---|
| `id` | number (int32) | asserted |
| `author` | string | asserted |
| `text` | string | asserted |
| `ownerId` | string (`"1"`) | present: the `Quote` entity is serialized as-is |
| `isDeleted` | boolean | present |
| `createdAt` | string, ISO-8601 UTC | present |

The test pins the exact property list `id, ownerId, author, text, isDeleted, createdAt`, so any change to the shape fails it.

## 2. `POST /api/quotes`: 400 validation responses

All three requests are sent **with a valid Bearer token**, so they reach validation.

**A. Blank fields (rejected by `QuoteRequestValidator`, which uses `IsNullOrWhiteSpace`)**
Request body: `{"author":"   ","text":""}`
**Actual response:** **400**, `Content-Type: application/problem+json`
```json
{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.1","title":"One or more validation errors occurred.","status":400,"errors":{"author":["Author is required."],"text":["Quote text is required."]},"traceId":"00-2fa071d760550679441cfee3652ad3ab-c098442b7d4023ca-03"}
```

**B. Too long after trimming (rejected by `Quote.Create`, the second layer)**

| Request body | Actual `errors` |
|---|---|
| `author` = 201 × `a`, `text` = `"Valid text"` | `{"author":["Author must be between 1 and 200 characters."]}` |
| `author` = `"Valid author"`, `text` = 1001 × `a` | `{"text":["Quote text must be between 1 and 1000 characters."]}` |

Both: **400**, `application/problem+json`, same `type` / `title` / `status` as in A.

**ValidationProblemDetails structure (observed and asserted):**

| Member | Value |
|---|---|
| `type` | `"https://tools.ietf.org/html/rfc9110#section-15.5.1"` |
| `title` | `"One or more validation errors occurred."` |
| `status` | `400` (number) |
| `errors` | object: **lower-case** field key → **array of strings** |
| `traceId` | string, W3C trace-parent format; logged, not asserted (changes per request) |

- **Required check:** reports every blank field at once.
- **Length check:** reports only the first failing field, author before text.

**Without a token** (same blank body): **401**, empty body, no `Content-Type`. Validation does not run.

## Tests executed

| # | Test | Result |
|---|---|---|
| 1 | `Get_quotes_page1_size10_returns_200_and_a_json_array_of_quotes` | Passed |
| 2 | `Post_quotes_blank_author_and_text_returns_400_validation_problem_with_both_keys` | Passed |
| 3 | `Post_quotes_too_long_field_returns_400_validation_problem_with_that_key` (author, 201) | Passed |
| 4 | `Post_quotes_too_long_field_returns_400_validation_problem_with_that_key` (text, 1001) | Passed |
| 5 | `Post_quotes_without_token_returns_401_with_empty_body` | Passed |

**Total: 5, Passed: 5, Failed: 0** (about 38 s, mostly building and starting the app per test).
The response bodies above are copied from the test output (`ITestOutputHelper`), not written by hand.

## Issues and limitations

- **In-memory TestServer, not a network socket.** It is the full ASP.NET Core pipeline over HTTP semantics, as
  in Day-12's tests, but Kestrel, ports and CORS were not involved.
- **SQLite, not SQL Server.** The default provider (`Database:Provider = Sqlite`) is what `dotnet run` uses.
  Day-12's own integration tests use SQL Server in Docker (Testcontainers); that setup was not used.
- **Expectations were written from reading the code, then confirmed by the run.** All 5 passed on the first
  run, so no test was seen failing.
- **Build lock:** a `QuotesApi.exe` already running from `Day-12/piece2/QuotesApi/bin` (PID 15176, started
  11:37) locked the output, and the first `dotnet test` failed with MSB3027. That process was left running. The
  tests were built with `--artifacts-path` pointing outside the repo, so Day-12's build folders are not used.
  The failed first attempt may have written ignored files under Day-12 `bin/`/`obj/`; no tracked file changed.
- **Build warnings (from the API's packages, not changed):** NU1903, known high-severity advisories for
  `System.Text.Json` 11.0.0 and `Microsoft.Bcl.Cryptography` 10.0.2.
- **Observations, not judged as bugs:**
  - GET returns internal fields (`ownerId`, `isDeleted`).
  - The page has no total count or paging metadata.
  - The 401 has no body.
