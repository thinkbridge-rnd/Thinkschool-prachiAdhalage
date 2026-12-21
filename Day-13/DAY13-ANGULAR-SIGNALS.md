# Day 13: Angular 21 signals, zoneless, standalone (QuotesApi frontend)

Frontend: `Day-13/quotes-ui` (Angular CLI 21.2.34, @angular/core 21.2.28, Node 24.16.0).
Backend it talks to: Week-1 QuotesApi, latest version `Day-12/piece2/QuotesApi` (commit `37ae68c`), run unchanged.

---

## 1. The brief

 Your task is to build a small Angular application against my actual Week-1 ASP.NET Core QuotesApi.
.

## 1. Inspect before implementing

My existing Angular project is located at:

Day-13/quotes-ui

Environment:
- Angular CLI: 21.2.34
- Angular Core: 21.2.28
- Node.js: 24.16.0

My original Latest ASP.NET Core QuotesApi is located at:

C:\Users\Prachi\thinkschool\day-12\quotesapi

Inspect the existing backend source code and identify its actual endpoints, request/response structures, JSON property names, pagination behaviour and running port.

Known endpoints to verify:

- GET /api/quotes?page=1&size=10
- POST /api/quotes
- GET /api/quotes/{id}
- DELETE /api/quotes/{id}

The expected quote fields are:
- id
- author
- text

Verify these against the actual backend. Do not invent or rename properties.

Do not modify the original backend.

## 2. Angular architecture

Implement the application using:

- Angular 21.
- Standalone components only.
- No NgModules.
- Zoneless change detection.
- signal() for writable state.
- computed() for derived state.
- effect() for appropriate side effects.
- inject() instead of constructor injection.
- HttpClient for actual API communication.

Preserve Angular 21's default zoneless configuration. Do not introduce unnecessary Zone.js dependencies or provideZoneChangeDetection().

## 3. Mandatory signals demonstration

Create at least two independent writable signals.

For example:

- quotes = signal<Quote[]>([])
- searchTerm = signal('')

Create a computed value that genuinely depends on both signals.

For example, filteredQuotes should filter the quote list according to searchTerm.

Verify that:
1. Updating quotes changes the computed result.
2. Updating searchTerm changes the computed result.

Use effect() for a genuine side effect, such as logging changes. Do not use effects unnecessarily for derived state.

## 4. Template requirements

Use Angular's new control flow:

- @if for conditional rendering.
- @for for rendering the quote list.
- @switch for handling application states.

The quote list MUST use:

@for (quote of filteredQuotes(); track quote.id)

Handle an empty list using @empty or an equivalent appropriate empty-state implementation.

## 5. Actual backend integration

Create a dedicated QuoteService using inject(HttpClient).

Use the actual API and its verified JSON field names.


Implement GET, client-side search and pagination only. Do not implement add or delete functionality.

Do not use mock data as a replacement for the actual API.

Keep the application simple and avoid unnecessary abstractions.

## 6. Verification and code review

After implementation:

- Build the Angular application.
- Run available tests.
- Verify the actual API request.
- Test successful API responses.
- Test an empty list.
- Test loading and error states.
- Test computed updates when each of the two signals changes.
- Verify @for uses track quote.id.
- Verify standalone architecture.
- Verify inject() instead of constructor injection.
- Verify zoneless configuration.



Do not fabricate bugs, test results or successful verification.


Also explain briefly what zoneless change detection changes compared with Zone.js-based change detection.

Show actual build and test outputs. Clearly identify anything that remains untested.

Start by inspecting the existing backend and Angular project. Report the actual API contract and proposed implementation before making changes.

Do not modify any files outside Day-13. Do not create a nested Git repository.
---

## 2. The real API contract (from the backend source, then checked live)

Source: `Day-12/piece2/QuotesApi/QuoteExtensions.cs`, `Quote.cs`, `QuoteRepository.cs`, `Program.cs`, `Properties/launchSettings.json`.

| Endpoint | Auth | Success | Errors |
|---|---|---|---|
| `GET /api/quotes?page&size` | anonymous | `200` plain JSON **array** | `400` ValidationProblem: `page < 1` → `errors.page`, `size` outside 1–100 → `errors.size` |
| `GET /api/quotes/{id:int}` | anonymous | `200` one quote | `404` |
| `POST /api/quotes` | JWT with `scope=quotes.write` | `201` | `400`, `401`, `403` (not used: out of scope) |
| `DELETE /api/quotes/{id:int}` | JWT, owner only | `204` soft delete | `401`, `403`, `404` (not used: out of scope) |

**Quote JSON (the entity is serialized directly, camelCase):**
```json
{"id":300002,"ownerId":"1","author":"Ada Achebe","text":"Patience is the beginning of wisdom. #0","isDeleted":false,"createdAt":"2026-12-18T08:36:49.1738419Z"}
```
`id`, `author`, `text` confirmed. Three more fields exist: `ownerId`, `isDeleted`, `createdAt` (nullable).

**Pagination:** `OrderBy(q => q.Id).Skip((page-1)*size).Take(size)`, defaults `page=1, size=10`, soft-deleted quotes excluded by a global query filter. **No total count, no page count, no metadata headers** (checked: the response has only `Content-Type`, `Date`, `Server`, `Transfer-Encoding`). A page past the end is `200 []`.

**Port:** `http://localhost:5130` (`http` profile). **No CORS policy** in `Program.cs`, so the UI uses an Angular dev-server proxy (`proxy.conf.json`: `/api` → `http://localhost:5130`).

**Search:** no endpoint accepts a search or filter parameter, so search filters the loaded page in the browser.

**Databases used for verification:** the API's default SQLite `quotes.db` (0 visible quotes, so a real empty list), and the Docker SQL Server container `day8-sql`, database `QuotesDb_Day11_Fix` (49,999 visible quotes), selected with `Database__Provider=SqlServer` plus a connection string passed as environment variables only.

---

## 3. The agent's output

Files: `quote.model.ts`, `quote.service.ts`, `app.ts`, `app.html`, `app.css`, `app.config.ts` (`provideHttpClient(withFetch())`), `proxy.conf.json`, `angular.json` (`proxyConfig`), tests `app.spec.ts` and `quote.service.spec.ts`.

### `src/app/quote.model.ts`
```ts
// Mirrors the JSON that QuotesApi (Day-12/piece2) returns for its Quote entity.
// ASP.NET Core serializes the entity's properties in camelCase.
export interface Quote {
  id: number;
  ownerId: string;
  author: string;
  text: string;
  isDeleted: boolean;
  createdAt: string | null; // UTC ISO string; null for quotes created before the column existed
}
```

### `src/app/quote.service.ts`
```ts
import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { Quote } from './quote.model';

@Injectable({ providedIn: 'root' })
export class QuoteService {
  private readonly http = inject(HttpClient);

  // Relative URL: in development the Angular dev server proxies /api to
  // http://localhost:5130 (proxy.conf.json), because QuotesApi has no CORS policy.
  private readonly baseUrl = '/api/quotes';

  // GET /api/quotes?page=&size= returns a plain array (no total count).
  // The API accepts page >= 1 and size 1..100.
  getQuotes(page: number, size: number): Observable<Quote[]> {
    const params = new HttpParams().set('page', page).set('size', size);
    return this.http.get<Quote[]>(this.baseUrl, { params });
  }
}
```

### `src/app/app.ts` (component)
```ts
import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, computed, effect, inject, signal } from '@angular/core';
import { Quote } from './quote.model';
import { QuoteService } from './quote.service';

export type LoadStatus = 'loading' | 'success' | 'error';

export const PAGE_SIZE = 10;

@Component({
  selector: 'app-root',
  templateUrl: './app.html',
  styleUrl: './app.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class App {
  private readonly quoteService = inject(QuoteService);

  readonly pageSize = PAGE_SIZE;

  // Writable state.
  readonly quotes = signal<Quote[]>([]);
  readonly searchTerm = signal('');
  readonly page = signal(1);
  readonly status = signal<LoadStatus>('loading');
  readonly errorMessage = signal('');
  // Bumped by retry() so the fetch effect runs again for the same page.
  private readonly reload = signal(0);

  // Derived state. filteredQuotes depends on BOTH quotes and searchTerm.
  // Search is client-side over the loaded page: the API has no search parameter.
  readonly filteredQuotes = computed(() => {
    const term = this.searchTerm().trim().toLowerCase();
    const quotes = this.quotes();
    if (!term) {
      return quotes;
    }
    return quotes.filter(
      (q) => q.author.toLowerCase().includes(term) || q.text.toLowerCase().includes(term),
    );
  });

  // The API returns no total count, so a full page is the only hint that
  // another page may exist.
  readonly hasNextPage = computed(() => this.quotes().length === PAGE_SIZE);
  readonly hasPreviousPage = computed(() => this.page() > 1);

  constructor() {
    // Side effect: fetch the current page whenever page() (or reload) changes.
    // onCleanup cancels the previous request, so a slow older response can
    // never overwrite a newer page.
    effect((onCleanup) => {
      const page = this.page();
      this.reload();
      this.status.set('loading');
      const subscription = this.quoteService.getQuotes(page, PAGE_SIZE).subscribe({
        next: (quotes) => {
          this.quotes.set(quotes);
          this.status.set('success');
        },
        error: (error: HttpErrorResponse) => {
          this.quotes.set([]);
          this.errorMessage.set(describeError(error));
          this.status.set('error');
        },
      });
      onCleanup(() => subscription.unsubscribe());
    });

    // Side effect: log whenever the visible result changes.
    effect(() => {
      console.log(
        `[quotes] page ${this.page()}: showing ${this.filteredQuotes().length} of ` +
          `${this.quotes().length} (search: "${this.searchTerm()}")`,
      );
    });
  }

  nextPage(): void {
    if (this.hasNextPage()) {
      this.page.update((p) => p + 1);
    }
  }

  previousPage(): void {
    if (this.hasPreviousPage()) {
      this.page.update((p) => p - 1);
    }
  }

  retry(): void {
    this.reload.update((n) => n + 1);
  }
}

function describeError(error: HttpErrorResponse): string {
  // status 0: the browser got no response at all.
  // 5xx with no body: in development the Angular dev-server proxy answers
  // 500 text/plain with an empty body when QuotesApi is not running. Real
  // QuotesApi errors always carry a ProblemDetails JSON body.
  if (error.status === 0 || (error.status >= 500 && !error.error)) {
    return 'Cannot reach the Quotes API. Is it running on http://localhost:5130?';
  }
  return `The Quotes API returned ${error.status} ${error.statusText}.`;
}
```

### `src/app/app.html` (template)
```html
<main>
  <h1>Quotes</h1>

  <label class="search">
    Search this page
    <input
      #search
      type="search"
      placeholder="Author or text"
      [value]="searchTerm()"
      (input)="searchTerm.set(search.value)"
    />
  </label>

  @switch (status()) {
    @case ('loading') {
      <p class="state" data-testid="loading">Loading quotes…</p>
    }
    @case ('error') {
      <div class="state error" data-testid="error" role="alert">
        <p>{{ errorMessage() }}</p>
        <button type="button" (click)="retry()">Retry</button>
      </div>
    }
    @case ('success') {
      @if (searchTerm().trim()) {
        <p class="summary" data-testid="summary">
          {{ filteredQuotes().length }} of {{ quotes().length }} quotes on this page match
          "{{ searchTerm().trim() }}"
        </p>
      }
      <ul class="quotes">
        @for (quote of filteredQuotes(); track quote.id) {
          <li data-testid="quote">
            <blockquote>{{ quote.text }}</blockquote>
            <span class="author">— {{ quote.author }}</span>
          </li>
        } @empty {
          <li class="state" data-testid="empty">
            @if (quotes().length === 0) {
              No quotes on this page.
            } @else {
              No quotes on this page match "{{ searchTerm().trim() }}".
            }
          </li>
        }
      </ul>
    }
  }

  <nav class="pager">
    <button type="button" (click)="previousPage()" [disabled]="!hasPreviousPage() || status() === 'loading'">
      Previous
    </button>
    <span data-testid="page">Page {{ page() }}</span>
    <button type="button" (click)="nextPage()" [disabled]="!hasNextPage() || status() === 'loading'">
      Next
    </button>
  </nav>
</main>
```

### `src/app/app.config.ts`
```ts
import { ApplicationConfig, provideBrowserGlobalErrorListeners } from '@angular/core';
import { provideHttpClient, withFetch } from '@angular/common/http';
import { provideRouter } from '@angular/router';

import { routes } from './app.routes';

// Zoneless by default in Angular 21: there is no zone.js dependency and no
// provideZoneChangeDetection(), so change detection is driven by signals,
// template events and markForCheck, not by Zone.js patching async APIs.
export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideRouter(routes),
    provideHttpClient(withFetch()),
  ],
};
```

### `proxy.conf.json`
```json
{
  "/api": {
    "target": "http://localhost:5130",
    "secure": false,
    "changeOrigin": true
  }
}
```

---

## 4. Verification log

Unit tests use `HttpTestingController` (Vitest + jsdom). "Live" means a real `curl` through the Angular dev server (`http://localhost:4200/api/quotes`, proxied to the running QuotesApi).

### States and edges exercised

| State / edge | How it was exercised | Evidence |
|---|---|---|
| **Real request** | Unit: request matched on method, URL and params. Live: `GET http://localhost:4200/api/quotes?page=1&size=10` through the proxy | Unit: `urlWithParams === '/api/quotes?page=1&size=10'`. Live: backend log `HTTP GET /api/quotes responded 200` |
| **Loading** | Unit: assert before flushing the request | `status() === 'loading'`, "Loading quotes…" rendered |
| **Success** | Unit: flush 3 quotes in the real JSON shape. Live (SQL Server): page 1 | 3 rows rendered in order. Live: `200` in 0.40 s, 10 quotes, ids 300002… |
| **Empty list** | Unit: flush `[]`. Live: SQLite `quotes.db` had 0 visible quotes | "No quotes on this page." Live: `[]` with `200` |
| **Empty search result** | Unit: `searchTerm` matching nothing | `@empty` shows `No quotes on this page match "…"` |
| **API error (500, ProblemDetails body)** | Unit: flush a ProblemDetails body like `ExceptionMiddleware` writes | "The Quotes API returned 500 Internal Server Error." Retry issues a new request |
| **API validation error (400)** | Unit: the exact body the API returns for `page=0`. Live: `page=0` → 400 `errors.page`, `size=101` → 400 `errors.size` | "returned 400 Bad Request" |
| **API not running (dev proxy)** | **Live:** API stopped, then `curl` through the proxy. Unit: that exact response | Live: `500 Internal Server Error`, `text/plain`, empty body. UI: "Cannot reach the Quotes API" (see section 5) |
| **Browser offline (status 0)** | Unit: `req.error(ProgressEvent)` | "Cannot reach the Quotes API" |
| **Race: stale page response** | Unit: page 1 → Next (page 2 in flight) → Previous before page 2 answers | `slowPage2.cancelled === true`, page 1 shown. **Mutation:** with `onCleanup` removed the test fails (`expected false to be true`) |
| **Pagination** | Unit: full page enables Next, a short page disables it, Previous re-fetches page 1. Live (SQL Server): p2 = 10 (first id 300013), p5000 = 9, p5001 = 0 | 4,999 × 10 + 9 = 49,999 = SQL `COUNT(*) WHERE IsDeleted = 0` |
| **computed: `quotes` changes** | Unit: append a Seneca quote, then `set([])` | `filteredQuotes` ids `[2]` → `[2, 4]` → `[]` |
| **computed: `searchTerm` changes** | Unit: `'seneca'` → `[2]`, `'happen'` → `[2, 3]`, plus typing in the input | DOM shows 2 rows and "2 of 3" |
| **effect (logging)** | Unit: spy on `console.log` | `[quotes] page 1: showing 1 of 3 (search: "seneca")` |
| **`track quote.id`** | Unit: replace quotes with new objects that have the same ids; DOM nodes must be reused. **Mutation:** with `track quote` the test fails | Same `<li>` nodes before and after |
| **Standalone / inject / zoneless** | grep over `src`, `angular.json`, `package.json` | `bootstrapApplication`, no `NgModule`, `inject()` only, no `zone.js` package, no `provideZoneChangeDetection` |

### Final outputs
```
ng test --watch=false
 Test Files  2 passed (2)
      Tests  15 passed (15)

ng build (production)
main-57AED6YA.js | main | 226.61 kB | 61.74 kB
Application bundle generation complete. [5.521 seconds]
```



## 5. Wrong assumption caught and fixed

**Assumption:** "If QuotesApi is down, `HttpClient` reports `status: 0`, so the app says *Cannot reach the Quotes API*." The agent wrote that branch and a passing unit test that simulated `status: 0`.

**How it was caught:** while building the verification log for this exercise, the "unreachable" edge was tested live rather than trusted. The QuotesApi process was stopped and the request sent through the dev server:
```
$ curl -s -D - "http://localhost:4200/api/quotes?page=1&size=10"
HTTP/1.1 500 Internal Server Error
Content-Type: text/plain
(empty body)
```
In development the browser talks to the **Angular dev-server proxy**, not to `:5130`. The proxy is up, so the browser never sees status 0. The app would have shown **"The Quotes API returned 500 Internal Server Error."**, which suggests the API crashed when in fact it wasn't running. The `status: 0` test passed because it simulated a situation that can't happen in this setup.

**Fix, grounded in the real API:** QuotesApi's own failures always have a body. `ExceptionMiddleware.cs` writes ProblemDetails JSON for 500s, and `Results.ValidationProblem` does the same for 400s. So a 5xx with **no body** comes from the proxy:
```ts
if (error.status === 0 || (error.status >= 500 && !error.error)) {
  return 'Cannot reach the Quotes API. Is it running on http://localhost:5130?';
}
```
**Proof:**
- A new test reproduces the exact live response (500, `text/plain`, empty body).
- With the old condition (`status === 0` only), it fails: `1 failed | 14 passed`. With the fix, all 15 pass.
- The existing 500 test now sends a real ProblemDetails body, so a genuine API 500 is still reported as an API error.


---

## 6. What breaks if the Week-1 API contract changes

`Quote` in `quote.model.ts` is a TypeScript interface. It exists only at compile time, so **a contract change compiles fine and fails at runtime**. The unit tests use fixtures of the current shape, so they would keep passing too; only the live check would notice. This table comes from reading the code; apart from the port row (observed live), the changes weren't run against a modified API.

| Contract change in QuotesApi | What happens in the UI | Loud or silent |
|---|---|---|
| `author` or `text` renamed (e.g. `Text` → `QuoteText`, serialized as `quoteText`) | With an empty search the rows render with blank text. Once someone types, `filteredQuotes` calls `q.text.toLowerCase()` on `undefined`, the `computed` throws a `TypeError`, and the list stops rendering | Silent until someone searches, then a crash |
| `id` renamed or removed | `track quote.id` is `undefined` for every row. Angular warns about duplicate track keys and re-creates every row on each change | Dev warning only |
| `GET /api/quotes` wrapped in an envelope (`{ items, totalCount, ... }`) | `quotes.set(object)`. `@for` over a non-iterable throws, and `filteredQuotes` calls `.filter` on an object when searching. `hasNextPage` (`undefined === 10`) becomes false | Loud |
| Query parameters renamed (e.g. `page`/`size` → `pageNumber`/`pageSize`) | Minimal APIs ignore unknown query parameters, so every request gets the defaults (page 1, size 10). Next stays enabled forever and every "page" shows the same 10 quotes | **Silent, the worst case** |
| `size` limit lowered below 10 | Every load returns `400` ValidationProblem, shown as "returned 400 Bad Request" | Loud |
| Ordering changed (e.g. `createdAt` descending) | Still works, but rows shift between pages as quotes are added | Silent, behavioural |
| Soft-delete filter removed | Deleted quotes appear: the UI never checks `isDeleted` | Silent |
| GET requires a JWT | `401` → error state "returned 401 Unauthorized" (no login in scope) | Loud |
| Port changes from 5130 / API not running | The proxy returns an empty 500 → "Cannot reach the Quotes API" (correct since the section 5 fix). Fix: change `proxy.conf.json` `target` | Loud (observed live) |
| `createdAt` format changes | Nothing: the UI doesn't display it | None |

**Mitigations (not implemented, kept out of scope):**
1. A small runtime guard in `QuoteService` (check `Array.isArray` and that `id`/`author`/`text` are present) to turn the silent cases into a clear error state.
2. A contract test that calls the running API and checks the field names, so a rename fails CI instead of production.
3. If the API adds `totalCount`, use it instead of guessing from a full page (`hasNextPage = page() < totalPages()`).

---

## 7. Zoneless vs Zone.js (short)

With Zone.js, Angular patches every async browser API (timers, promises, events, XHR). After any of them finishes, it runs change detection over the component tree, whether or not anything changed. Zoneless (the Angular 21 default, kept here) removes that patching. The view updates only when Angular is told something changed: a signal read by a template is set, a template event fires, an `async` pipe emits, or `markForCheck()` is called. That gives a smaller bundle, fewer unnecessary checks and cleaner stack traces. The catch is that state changed outside signals won't render, which is why all state in this app lives in signals.

---

## Run it
```powershell
# Backend (unchanged). Default SQLite, or SQL Server in Docker:
docker start day8-sql
$env:Database__Provider = "SqlServer"
$env:ConnectionStrings__QuotesDbSqlServer = "Server=localhost,1433;Database=QuotesDb_Day11_Fix;User Id=sa;Password=<sa password>;TrustServerCertificate=True"
dotnet run --project Day-12/piece2/QuotesApi --launch-profile http

# Frontend
cd Day-13/quotes-ui
npm start          # http://localhost:4200, /api proxied to :5130
npx ng test --watch=false
```
