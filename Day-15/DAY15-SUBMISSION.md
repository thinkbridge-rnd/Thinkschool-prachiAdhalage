# Day 15: HttpClient + Functional Interceptors

**App:** `Day-15/quotes-ui`. It is a copy of `Day-14/piece2/quotes-ui` (the latest Day-14 app), with the HTTP layer rebuilt.
**API:** Week-1 Quotes API, `Day-12/piece2/QuotesApi`, unchanged. Its contract was recorded first by running it
(`Day-15/CHARACTERIZATION-TEST-RESULTS.md`, 5 of 5 tests passed).
---

## 1. Brief given to the agent

### characterization testing brief

I want you to perform ONLY API characterization testing for my existing Week-1 ASP.NET Core Quotes API.



1. Inspect my existing Week-1 Quotes API and identify the actual endpoints and their response formats. Do not modify the backend.

2. Write and run characterization tests for these actual endpoints:

GET /api/quotes?page=1&size=10
- Verify the actual HTTP status.
- Verify the response is a JSON array.
- Verify each quote contains `id`, `author`, and `text` with their actual data types.

POST /api/quotes
- Send an invalid request that genuinely triggers a 400 response.
- Use valid authentication if required.
- Verify the actual 400 response and its ValidationProblemDetails structure, including the real validation error keys and messages.

Also test any other existing quote endpoint only if necessary to establish its actual contract. Do not add unnecessary tests.

5. Use the existing test framework and project wherever possible. Tests must exercise the real API through HTTP, not simply mock the endpoint. Use an isolated test database if needed.

6. Save the test results in:

`Day-15/CHARACTERIZATION-TEST-RESULTS.md`

The Markdown file must include:
- Endpoints tested.
- Actual request used.
- Actual response status codes.
- Actual successful JSON response shape.
- Actual 400 validation response structure.
- Tests executed and their results (passed/failed).
- Any issue or limitation encountered.

Keep the report concise and based only on actual test results. Do not invent responses or claim tests passed unless they were executed.

Important restrictions:
- Do not implement Angular HttpClient.
- Do not create interceptors.
- Do not implement retry logic.
- Do not change backend behavior.
- Do not modify Day-12, Day-13 or Day-14.
- Do not commit or push.
- Stay on the `day-15` branch.

Complete the tests and return the final Markdown report for my review. Do not proceed to any other Day-15 implementation.


### phase-2 implementation brief 


Now implement the Day-15 Angular frontend inside:

`Day-15/quotes-ui`

Do not modify previous assignments or backend code.

## 1. Inspect before implementing

Understand the existing QuoteService, AuthService, JWT token handling, Angular configuration and quote models.

Use the actual verified API contract:

GET `/api/quotes?page=1&size=10`
- Returns a plain JSON array.
- Each quote contains id (number), author (string), text (string), ownerId, isDeleted and createdAt.

POST `/api/quotes`
- Requires authentication.
- Invalid input returns HTTP 400 with ValidationProblemDetails.
- Empty author: "Author is required."
- Empty text: "Quote text is required."
- Author maximum: 200 characters.
- Text maximum: 1000 characters.
- Unauthenticated POST returns 401 with an empty body.

Do not invent response formats.

## 2. Implement HttpClient

- Configure Angular HttpClient.
- Create a typed QuoteService.
- Fetch quotes using GET `/api/quotes?page=N&size=N`.
- Use proper TypeScript interfaces.
- Keep HTTP logic inside services.

## 3. Implement functional interceptors

Authentication interceptor:
- Add the existing JWT token as a Bearer Authorization header.
- Do not add an empty token.
- Do not overwrite an existing Authorization header.
- Do not attach tokens to unrelated external requests.

Retry interceptor:
- Retry eligible GET requests only.
- Use exponential backoff.
- Document retry count and delays.
- Do not retry 400, 401 or 403 responses.
- Never automatically retry POST, PATCH or DELETE.
- Respect cancellation.

Error interceptor:
- Map ProblemDetails and ValidationProblemDetails into a typed application error.
- Preserve field-level validation messages.
- Provide friendly messages for 400, 401, 403, 404 and 500.
- Handle network errors.

Register interceptors using provideHttpClient() and withInterceptors().

## 4. Implement the UI

Create a simple quote-list interface with:
- Loading state.
- Successful response.
- Empty state.
- API/network error.
- Friendly 4xx error messages.

Use the actual API, not hardcoded sample data.

## 5. write testing script for below 

Exercise:
- Loading.
- Successful quote retrieval.
- Empty response.
- API unavailable.
- 400 validation response.
- 401 and 403.
- JWT header attachment.
- GET retry with backoff.
- Confirmation that POST is not retried.


## 6. Submission

Update `Day-15/DAY15-SUBMISSION.md` with:
- Brief given to the agent.
- Implementation summary.
- Interceptor explanations.
- Verification log.
- API contract-change risks.
- Short explanation of HttpClient and interceptors.

Keep the explanation simple and grounded in the actual API.

## Git restrictions

- Stay on `day-15`.
- Do not commit.
- Do not push.
- Do not merge.
- Do not modify previous assignment folders.
- Preserve all existing uncommitted changes.

At the end, show git status, changed files and test results. Stop for my review.


---

## 2. Implementation summary

| File | What |
|---|---|
| `core/http/api-error.ts` | **New.** `ApiError` (kind, status, friendly message, `fieldErrors`, parsed `problem`) and `toApiError()` |
| `core/http/error.interceptor.ts` | **New.** Turns every `HttpErrorResponse` into an `ApiError` |
| `core/http/retry.interceptor.ts` | **New.** Retries GET only, with exponential backoff; `RETRY_CONFIG` token |
| `core/http/api-interceptors.ts` | **New.** `API_INTERCEPTORS = [auth, error, retry]`, used by the app and the tests |
| `auth/auth.interceptor.ts` | **Fixed:** keeps an existing header, skips blank tokens, reads the token `untracked` |
| `app.config.ts` | `provideHttpClient(withFetch(), withInterceptors(API_INTERCEPTORS))` |
| `quote.service.ts` | Same typed methods (`getQuotes`, `getQuoteById`, `createQuote`); comments point to the verified contract |
| `app.ts` | List and detail read `ApiError` (`error.message`; `kind === 'not-found'` for the detail) |
| `create-quote/create-quote-form.ts` | Reads `ApiError`; `fieldErrors` go onto the fields; no "Try again" for 400/401/403 |
| `auth/sign-in.ts` | Reads `ApiError` (`unauthorized` → "Email or password is incorrect.") |

**List UI states.** These states already existed in the Day-14 app; the text now comes from the error interceptor:

| State | What the user sees |
|---|---|
| Loading | "Loading quotes…", also while a retry is waiting |
| Success | The quotes, from `GET /api/quotes` |
| Empty | "No quotes on this page." |
| Error | `role="alert"` with a friendly message and a Retry button |

**Types** match the recorded response:
- `Quote { id: number; ownerId: string; author: string; text: string; isDeleted: boolean; createdAt: string | null }`
- `CreateQuoteRequest { author; text }`

---

## 3. Interceptors explained

The order is `authInterceptor → errorInterceptor → retryInterceptor`. A request passes through them in that
order, and the response or error comes back in reverse.

**Auth (`auth/auth.interceptor.ts`).** Adds `Authorization: Bearer <token>` only when all of these hold:
- the URL starts with `/api/`. The dev proxy sends `/api` to QuotesApi, so `https://x/api/...` and `//x/api/...`
  never get the token.
- the request has no `Authorization` header yet;
- the token is not empty or blank.

It sits first, so the header is added once, and each retry re-sends the same request.

**Error (`core/http/error.interceptor.ts` + `api-error.ts`).**

| Response | `kind` | Message shown |
|---|---|---|
| status 0, or 5xx with **no body** | `network` | "Cannot reach the Quotes API. Check your connection and that the API is running, then try again." |
| 400 with `errors` | `validation` | "Some values were not accepted by the Quotes API. Please check them and try again." `fieldErrors` = the API's `errors`, keys and messages unchanged |
| 400 without `errors` | `bad-request` | "The request was not valid. Please check what you entered and try again." |
| 401 (empty body) | `unauthorized` | "You are not signed in, or your session has expired. Please sign in." |
| 403 (empty body) | `forbidden` | "You do not have permission to do this." |
| 404 (empty body) | `not-found` | "The item you asked for was not found. It may have been deleted." |
| 5xx with ProblemDetails | `server` | "Something went wrong on the server. Please try again later." |
| anything else | `unknown` | "Something went wrong. Please try again." |

- **The response body is never shown to the user.** It is kept in `ApiError.problem` (title, detail, traceId).
- **Why a 5xx with no body counts as "network":** QuotesApi's own 500s always carry ProblemDetails
  (`ExceptionMiddleware`). The Angular dev proxy answers 500 with an empty body when the API is down.
- **The 500 body shape** was read from `ExceptionMiddleware`; it was not captured by the characterization run.

**Retry (`core/http/retry.interceptor.ts`).**
- **Default:** 2 retries. It waits **500 ms** before retry 1 and **1000 ms** before retry 2
  (`baseDelayMs × 2^(n-1)`), so at most 3 requests over about 1.5 s.
- **Method:** only `GET` is retried. POST, PUT, PATCH and DELETE are sent once: a POST that reached the API
  before the connection dropped would create the quote twice.
- **Retried statuses:** 0, 500, 502, 503 and 504.
- **Not retried:** 400, 401, 403, 404 and every other status.
- **Cancellation:** `retry()` + `timer()` belong to the caller's Observable. Unsubscribing (a page change through
  the effect cleanup, or `switchMap` for the detail) cancels the wait, and HttpClient aborts an in-flight request.

---

## 4. Verification log

**Unit tests (`npx ng test --watch=false`, run 2026-12-23): 124 of 124 passed in 9 files.**

| Spec | Tests | Covers |
|---|---|---|
| `core/http/retry.interceptor.spec.ts` (**new**) | 13 | Default 2 × (500, 1000 ms); GET 503 → retry at exactly 500 ms then 1000 ms → success; gives up after 3 requests with one `ApiError`; GET 400/401/403/404 not retried; POST/PUT/PATCH/DELETE never retried (503 and status 0); unsubscribing during the wait sends nothing; unsubscribing during a retry aborts it. Uses fake timers. |
| `core/http/error.interceptor.spec.ts` (**new**) | 11 | The recorded 400 body → `validation` with both fields unchanged; single-field length 400; 400 without `errors`; 401/403/404 with no body; 500 ProblemDetails → friendly text; status 0 and empty 5xx → `network`; other status → `unknown`; success passes through |
| `app.http.spec.ts` (**new**) | 7 | Whole app plus the real chain **with retries on**: API unavailable (loading while retrying, error after 3 attempts); a transient 503 recovers; the JWT goes on POST but not on the anonymous GET; POST 500 sent **once**; the recorded 400 shows "Author is required." / "Quote text is required." on the fields; 401 and 403 on save |
| `auth/auth.spec.ts` | 10 | +3 new: existing header kept, blank token not sent, absolute and protocol-relative URLs get no token |
| `app.spec.ts` | 33 | Loading, success, empty, errors, detail and paging; +1 new: signing in and out does not re-fetch the list |
| `create-quote-form.spec.ts`, `sign-in.spec.ts`, `quote-validators.spec.ts`, `quote.service.spec.ts` | 28 + 5 + 15 + 2 | Day-14 tests, now run through the real interceptor chain |

- **Retries in the Day-14 specs:** they use the real `API_INTERCEPTORS` with retries turned off (`NO_RETRY`).
  Retries are covered by the specs marked new.




---

## 5. Bugs caught and fixed

**Main bug: signing in re-fetched the quote list (found while testing, red first, then green).**
- The list loads inside an `effect()`, and HttpClient runs interceptors synchronously on subscribe.
- `authInterceptor` read `accessToken()`, which is a signal, so the effect started depending on the session.
- Every sign-in, sign-out or 401 `clearSession()` then silently re-sent `GET /api/quotes` and cancelled the request
  in flight.
- **Why it was hidden in Day-14:** the Day-14 component tests used `provideHttpClient()` without interceptors,
  so it never showed.
- **How it was found:** once the specs ran the real chain, the 401 flow test failed with *"Expected no open
  requests, found 1: GET /api/quotes?page=1&size=10"*.
- **Fix:** read the token with `untracked(...)` in the interceptor.
- **Regression test:** "signing in and out does not re-send GET /api/quotes". The mutation check above shows it
  fails without the fix.
- The Day-14 interceptor reads the token the same way, but that was not tested in Day-14 and Day-14 was left unchanged.

**Also fixed: the inherited auth interceptor broke two Day-15 rules.** The new tests were run against the old
code first, and both failed:
- it **overwrote** a caller's header: expected `['Bearer caller-token']`, got `['Bearer access-1']`;
- it sent a header for a blank token.

---

## 6. API contract-change risks

`Quote`, `CreateQuoteRequest`, the field keys `author`/`text` and the limits 200/1000 are copied by hand from the
API. HTTP unit tests use recorded bodies, so they keep passing after an API change. The characterization tests
(Phase 1) are what would catch it.

| API change | Effect in this UI |
|---|---|
| List wrapped in an envelope (`{ items, total }`) | `quotes()` holds an object, not an array; `@for` fails; the list breaks |
| `author` / `text` renamed | List shows blanks; a 400 keyed by the new name matches no field, so the user sees only the generic alert |
| 400 no longer ValidationProblemDetails | `kind` becomes `bad-request`; field messages are lost; only the generic text shows |
| 401/403 start sending a body | Still mapped by status; no change |
| Own 500s lose their ProblemDetails body | They would be shown as "Cannot reach the Quotes API" (`network`) |
| Endpoint becomes non-idempotent on GET | Retry would repeat it; the retry rules assume GET is safe |
| A size limit changes | The client blocks or allows values that differ from the API; the API's 400 still lands on the field |

**Mitigation:** re-run `Day-15/QuotesApi.CharacterizationTests` whenever the API changes, and ideally generate
the TypeScript types from an OpenAPI document.

---

## 7. HttpClient and interceptors, in short

- **HttpClient** is Angular's typed HTTP service. `http.get<Quote[]>(url, { params })` returns an Observable that
  sends the request when subscribed and aborts it on unsubscribe. Only `QuoteService` and `AuthService` use it.
- **A functional interceptor** is a function `(req, next) => Observable`. It sits between every call and the
  network, like ASP.NET Core middleware. It can change the request (auth header), react to the response (map
  errors), or call `next` again (retry).
- They are registered in order with `provideHttpClient(withInterceptors([...]))`, and `inject()` works inside them.

---

## 8. Test and build results

| Check | Result |
|---|---|
| Phase 1 API characterization (`dotnet test`) | 5 / 5 passed |
| Unit tests (`npx ng test --watch=false`) | **124 / 124 passed** (9 files) |
| Production build (`npx ng build`) | **Succeeded** |
| Real browser against the running API | Done |
