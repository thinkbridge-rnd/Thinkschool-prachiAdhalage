# Day 13, Assignment 2: Quotes List + Detail

Frontend: `Day-13/quotes-ui` (Angular 21.2, standalone, zoneless), branch `day-13-clean`, not committed.
Backend: Week-1 QuotesApi (`Day-12/QuotesApi` and `Day-12/piece2/QuotesApi` have identical quote endpoints), run unchanged.

---

## 1. The brief

Brief:

# Day 13 — Assignment 2: Quotes List + Detail

Extend my existing Angular 21 project at `Day-13/quotes-ui` to implement a Quotes List + Detail feature using my existing Week-1 ASP.NET Core QuotesApi.

**Do not recreate the project or rewrite working code unnecessarily. Do not modify the backend.**

### 1. Inspect first

Before coding, inspect the existing Angular components, QuoteService, Quote model, configuration, proxy and tests.

Also inspect the backend at:

`C:\Users\Prachi\thinkschool\day-12\quotesapi`

Verify the actual API contract and report your proposed changes before implementation.

### 2. Actual API

Use these endpoints:

- `GET /api/quotes?page=1&size=10` — returns a plain JSON array.
- `GET /api/quotes/{id}` — returns one quote or HTTP 404.

Actual Quote properties:

- `id: number`
- `ownerId: string`
- `author: string`
- `text: string`
- `isDeleted: boolean`
- `createdAt: string | null`

Backend URL: `http://localhost:5130`

Use the existing Angular proxy. Do not invent API fields or change the backend.

### 3. Implementation

Extend the existing application to:

- Display a list of quotes.
- Allow selecting a quote.
- Fetch its details using `GET /api/quotes/{id}`.
- Display the selected quote's complete details.
- Preserve existing search and pagination.
- Handle loading, error and empty states independently for the list and detail sections.

Follow Angular 21 practices:

- Standalone components, no NgModules.
- Zoneless configuration.
- `signal()` for writable state.
- `computed()` for derived state where appropriate.
- `effect()` only for genuine side effects.
- `inject()` instead of constructor injection.
- HttpClient for API calls.
- Strict TypeScript typing. No `any`.
- Use `@if`, `@for` with `track quote.id`, and `@switch` where appropriate.

Reuse the existing Quote model and QuoteService. Extend the service with `getQuoteById(id: number): Observable<Quote>`.

### 4. Verification

Verify:

- Successful list and detail API requests.
- Loading, error, empty and 404 states.
- Independent list and detail loading.
- The stale-response race described above.
- Existing search and pagination.
- No `any` types.
- Standalone and zoneless architecture.
- Use of `inject()`.

Run the unit tests and production build. Report actual outputs only.

### 5. Code review and final report

First show me which files you plan to modify and how you will handle the race condition. Wait for my approval before implementing.

Finally, provide:

- The brief used.
- Actual component and service code.
- Verification log.
- What could break if the API contract changes.
- Actual build and test results.
- Anything not tested.

Do not modify files outside `Day-13/quotes-ui` or create a nested Git repository. not create a nested Git repository.

---

## 2. API contract (verified in source and live)

| Endpoint                                | Source (`QuoteExtensions.cs`)                                 | Live, through `http://localhost:4200` proxy, SQL Server `QuotesDb_Day11_Fix`                                                                                                                                            |
| --------------------------------------- | ------------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `GET /api/quotes?page=1&size=10`        | `Results.Ok(quotes)`, a plain array, `OrderBy(Id)`, Skip/Take | `200`, array starting `{"id":300002,"ownerId":"1","author":"Ada Achebe",...}`                                                                                                                                           |
| `GET /api/quotes/{id:int}` found        | `Results.Ok(quote)`                                           | `GET /api/quotes/300002` → `200`, `application/json`, `{"id":300002,"ownerId":"1","author":"Ada Achebe","text":"Patience is the beginning of wisdom. #0","isDeleted":false,"createdAt":"2026-12-18T08:36:49.1738419Z"}` |
| `GET /api/quotes/{id:int}` absent       | `Results.NotFound()` (no body)                                | `GET /api/quotes/1` → `404`, `content-length: 0`; `/api/quotes/999999999` → `404`, 0 bytes                                                                                                                              |
| `GET /api/quotes/{id:int}` soft-deleted | `HasQueryFilter(q => !q.IsDeleted)` hides it → `404`          | SQL `IsDeleted = 1` ids 300004 and 300001 → both `404`, 0 bytes                                                                                                                                                         |

The 6 fields in the brief match `Quote.cs` and the live JSON exactly; `quote.model.ts` needed no change. Because `isDeleted` is always `false` in a successful detail (soft-deleted quotes 404), the detail always shows "Deleted: No".

---

## 3. Design

- **One component, extended** (no rewrite). The list code, its fetch `effect` and its tests are unchanged.
- **List state (existing):** `quotes`, `searchTerm`, `page`, `status`, `errorMessage` signals; `filteredQuotes`, `hasNextPage`, `hasPreviousPage` computed.
- **Detail state (new), independent of the list:**
  - `selectedId = signal<number | null>(null)` drives the row highlight (`aria-pressed`).
  - `detail = toSignal(selection$.pipe(switchMap(id => loadDetail(id))), { initialValue: idle })`.
  - `DetailState` is a discriminated union: `idle | loading(id) | success(quote) | not-found(id) | error(id, message)`. The template uses `@let d = detail(); @switch (d.status)`, and strict templates narrow `d.quote` / `d.message` per case.
- **Race strategy:** `switchMap` unsubscribes from the previous inner request when a new id arrives. HttpClient aborts that request, so neither its late success nor its late error can reach `detail`.
- **Why a `Subject`:** a signal ignores a value equal to the current one, so `toObservable(selectedId)` would not re-emit for Retry or re-selecting the same quote. The `Subject` always emits.
- **No `effect()` for the detail:** it's derived state (`toSignal`), not a side effect. `toSignal` unsubscribes when the component is destroyed.
- **Detail survives list changes:** changing page or search doesn't clear the detail; it was fetched separately.
- **Idle hint follows the list (`detailHint` computed):** the idle panel says "Select a quote…" only when there's a visible row to select. Otherwise it says "Waiting for quotes to load…" or "There are no quotes to select." (added by the fix in section 5a).

---

## 4. Component and service code (as on disk)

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

  // GET /api/quotes/{id} returns one quote, or 404 with no body when the id
  // does not exist or the quote is soft-deleted (global query filter).
  getQuoteById(id: number): Observable<Quote> {
    return this.http.get<Quote>(`${this.baseUrl}/${id}`);
  }
}
```

### `src/app/app.ts` (component)

```ts
import { DatePipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  inject,
  signal,
} from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { Observable, Subject, catchError, map, of, startWith, switchMap } from 'rxjs';
import { Quote } from './quote.model';
import { QuoteService } from './quote.service';

export type LoadStatus = 'loading' | 'success' | 'error';

// State of the detail panel, independent of the list's LoadStatus.
export type DetailState =
  | { status: 'idle' }
  | { status: 'loading'; id: number }
  | { status: 'success'; quote: Quote }
  | { status: 'not-found'; id: number }
  | { status: 'error'; id: number; message: string };

export const PAGE_SIZE = 10;

const IDLE_DETAIL: DetailState = { status: 'idle' };

@Component({
  selector: 'app-root',
  imports: [DatePipe],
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

  // Text for the idle detail panel. Only invite a selection when there is a
  // visible row to select: not for an empty page, an empty search result,
  // or while the list is loading or has failed.
  readonly detailHint = computed(() => {
    if (this.status() === 'loading') {
      return 'Waiting for quotes to load…';
    }
    if (this.status() === 'success' && this.filteredQuotes().length > 0) {
      return 'Select a quote to see its details.';
    }
    return 'There are no quotes to select.';
  });

  // ---- Detail (GET /api/quotes/{id}) ----
  // The id the user selected last; drives the row highlight.
  readonly selectedId = signal<number | null>(null);
  // A Subject (not toObservable(selectedId)) so selecting the same id again,
  // or Retry, always emits: a signal ignores a value equal to the current one.
  private readonly selection$ = new Subject<number>();

  // switchMap unsubscribes from the previous detail request as soon as a new
  // id is selected. HttpClient aborts that request, so a slower, older
  // response (or error) can never overwrite the latest selection.
  readonly detail = toSignal(this.selection$.pipe(switchMap((id) => this.loadDetail(id))), {
    initialValue: IDLE_DETAIL,
  });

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

  selectQuote(id: number): void {
    this.selectedId.set(id);
    this.selection$.next(id);
  }

  retryDetail(): void {
    const id = this.selectedId();
    if (id !== null) {
      this.selection$.next(id);
    }
  }

  private loadDetail(id: number): Observable<DetailState> {
    return this.quoteService.getQuoteById(id).pipe(
      map((quote): DetailState => ({ status: 'success', quote })),
      catchError((error: unknown) => of(toDetailError(id, error))),
      startWith<DetailState>({ status: 'loading', id }),
    );
  }
}

function toDetailError(id: number, error: unknown): DetailState {
  if (error instanceof HttpErrorResponse) {
    // 404: unknown id or soft-deleted quote (QuotesApi returns no body).
    if (error.status === 404) {
      return { status: 'not-found', id };
    }
    return { status: 'error', id, message: describeError(error) };
  }
  return { status: 'error', id, message: 'Unexpected error while loading the quote.' };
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

  <div class="layout">
    <section class="list" aria-label="Quotes list">
      @switch (status()) { @case ('loading') {
      <p class="state" data-testid="loading">Loading quotes…</p>
      } @case ('error') {
      <div class="state error" data-testid="error" role="alert">
        <p>{{ errorMessage() }}</p>
        <button type="button" (click)="retry()">Retry</button>
      </div>
      } @case ('success') { @if (searchTerm().trim()) {
      <p class="summary" data-testid="summary">
        {{ filteredQuotes().length }} of {{ quotes().length }} quotes on this page match "{{
        searchTerm().trim() }}"
      </p>
      }
      <ul class="quotes">
        @for (quote of filteredQuotes(); track quote.id) {
        <li data-testid="quote">
          <button
            type="button"
            class="quote-button"
            [class.selected]="quote.id === selectedId()"
            [attr.aria-pressed]="quote.id === selectedId()"
            (click)="selectQuote(quote.id)"
          >
            <blockquote>{{ quote.text }}</blockquote>
            <span class="author">— {{ quote.author }}</span>
          </button>
        </li>
        } @empty {
        <li class="state" data-testid="empty">
          @if (quotes().length === 0) { No quotes on this page. } @else { No quotes on this page
          match "{{ searchTerm().trim() }}". }
        </li>
        }
      </ul>
      } }

      <nav class="pager">
        <button
          type="button"
          (click)="previousPage()"
          [disabled]="!hasPreviousPage() || status() === 'loading'"
        >
          Previous
        </button>
        <span data-testid="page">Page {{ page() }}</span>
        <button
          type="button"
          (click)="nextPage()"
          [disabled]="!hasNextPage() || status() === 'loading'"
        >
          Next
        </button>
      </nav>
    </section>

    <aside class="detail" aria-label="Quote details" data-testid="detail">
      <h2>Details</h2>
      @let d = detail(); @switch (d.status) { @case ('idle') {
      <p class="state" data-testid="detail-idle">{{ detailHint() }}</p>
      } @case ('loading') {
      <p class="state" data-testid="detail-loading">Loading quote {{ d.id }}…</p>
      } @case ('not-found') {
      <p class="state" data-testid="detail-not-found" role="alert">
        Quote {{ d.id }} was not found. It may have been deleted.
      </p>
      } @case ('error') {
      <div class="state error" data-testid="detail-error" role="alert">
        <p>{{ d.message }}</p>
        <button type="button" (click)="retryDetail()">Retry</button>
      </div>
      } @case ('success') {
      <dl data-testid="detail-quote">
        <dt>Text</dt>
        <dd data-testid="detail-text">{{ d.quote.text }}</dd>
        <dt>Author</dt>
        <dd data-testid="detail-author">{{ d.quote.author }}</dd>
        <dt>Id</dt>
        <dd data-testid="detail-id">{{ d.quote.id }}</dd>
        <dt>Owner id</dt>
        <dd data-testid="detail-owner">{{ d.quote.ownerId }}</dd>
        <dt>Created (UTC)</dt>
        <dd data-testid="detail-created">
          @if (d.quote.createdAt) { {{ d.quote.createdAt | date: 'yyyy-MM-dd HH:mm:ss' : 'UTC' }} }
          @else { Unknown }
        </dd>
        <dt>Deleted</dt>
        <dd data-testid="detail-deleted">{{ d.quote.isDeleted ? 'Yes' : 'No' }}</dd>
      </dl>
      } }
    </aside>
  </div>
</main>
```

---

## 5. Verification log

Unit: Vitest + jsdom with `HttpTestingController`, plus a stubbed `QuoteService` with hand-resolved `Subject`s for the controlled race. Live: `curl` through the Angular dev server proxy (`:4200` → `:5130`), backend on Docker SQL Server `QuotesDb_Day11_Fix`.

| What                                                       | How                                                                                                                 | Result                                                                                                                     |
| ---------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------- |
| List request                                               | Unit: URL and params; live: `GET /api/quotes?page=1&size=3` via proxy                                               | `/api/quotes?page=1&size=10`; live `200`                                                                                   |
| Detail request                                             | Unit: click a row → `GET /api/quotes/2`; service test `/api/quotes/300002`; live `GET /api/quotes/300002` via proxy | Correct URL and method; live `200` with full JSON                                                                          |
| Detail success, all 6 fields                               | Unit: flush a quote with `ownerId: '7'`, `createdAt: '2026-12-18T08:36:49.1738419Z'`                                | Text, author, id `2`, owner `7`, created `2026-12-18 08:36:49` (UTC), deleted `No`                                         |
| `createdAt: null`                                          | Unit                                                                                                                | "Unknown"                                                                                                                  |
| Detail idle, list has rows                                 | Unit: no selection                                                                                                  | "Select a quote…", no detail request sent                                                                                  |
| **Detail idle, empty list**                                | Unit: `GET /api/quotes?page=1&size=10` → `[]`                                                                       | List: "No quotes on this page."; detail: "There are no quotes to select." (section 5a)                                     |
| **Detail idle, search matches nothing**                    | Unit                                                                                                                | "There are no quotes to select." (section 5a)                                                                              |
| **Detail idle, list loading / failed**                     | Unit: before the list answers, then list `500`                                                                      | Never "Select a quote…" (section 5a)                                                                                       |
| Detail loading                                             | Unit: before flush                                                                                                  | "Loading quote 2…" and the row has `aria-pressed="true"`                                                                   |
| Detail 404                                                 | Unit: `404` with no body (the API's real shape); live: absent id 1 and soft-deleted 300004, 300001                  | "Quote 1 was not found…"; list still `success` with 3 rows, no list error                                                  |
| Detail error + retry                                       | Unit: `500` ProblemDetails, then Retry                                                                              | "returned 500 Internal Server Error"; list unaffected; Retry re-requests `/api/quotes/3` → success                         |
| Independent: detail loading, list stays                    | Unit                                                                                                                | List `success`, 3 rows, no list spinner                                                                                    |
| Independent: list loading and list error, detail stays     | Unit: Next → page 2 pending → page 2 fails with `500`                                                               | List spinner, then list error; detail stays `success` showing "Author 1"                                                   |
| Search hides the selected row                              | Unit                                                                                                                | 1 row visible; detail still shows Seneca                                                                                   |
| **Race (HTTP)**                                            | Unit: select A (1), select B (2) before A answers, flush B                                                          | `reqA.cancelled === true`; B shown                                                                                         |
| **Race (controlled): B first, then A**                     | Unit: stub returns one `Subject` per id; resolve B, then A                                                          | `detail()` stays `success` with B (Seneca); "Marcus Aurelius" never appears                                                |
| **Race: late error for A**                                 | Unit: resolve B, then error A                                                                                       | Still `success` with B                                                                                                     |
| No over-cancelling                                         | Unit: select A only, resolve A                                                                                      | A shown                                                                                                                    |
| **Mutation check**                                         | `switchMap` → `mergeMap`, run tests, restore                                                                        | **3 failed / 25 passed** (run when the suite had 28 tests): both race tests and the late-error test fail; restored → 28/28 |
| Existing list, search, pagination, list race, error states | The 15 earlier tests, unchanged                                                                                     | All pass                                                                                                                   |
| No `any`                                                   | `grep` for `: any`, `<any>`, `as any`, `any[]` in `src`                                                             | none                                                                                                                       |
| Standalone / zoneless / `inject()`                         | `grep` for `NgModule`, `zone.js`, `provideZoneChangeDetection`, constructor parameters                              | only matches are a comment in `app.config.ts`; `inject()` in `App` and `QuoteService`; `constructor()` has no parameters   |
| `@for … track quote.id`                                    | `grep app.html`                                                                                                     | `@for (quote of filteredQuotes(); track quote.id)`                                                                         |
| Dev server serves the new build                            | `curl http://localhost:4200/main.js`                                                                                | contains "Select a quote to see its details", `selectQuote`, `switchMap`                                                   |

**Problem found during verification:** the `ng serve` process left over from earlier in the session (PID 28448) was serving **stale code**: its `main.js` had the list but no detail panel, so its file watcher had missed the changes. I stopped it, started a fresh one, and confirmed the new code is served. Anyone with an old dev server running should restart it before checking the feature in a browser.

---

## 5a. Bug caught and fixed: incorrect empty-state behaviour

**Reported by the reviewer:** "When the API returned an empty list, the UI still displayed 'Select a quote to see its details.'"

**Cause:** the idle case of the detail panel was hard-coded:

```html
@case ('idle') {
<p class="state" data-testid="detail-idle">Select a quote to see its details.</p>
}
```

It ignored the list completely, so it told the user to select a quote when there was nothing to select:

- the API returned an empty list: `GET /api/quotes?page=1&size=10` → `200 []` (the real API does this for an empty database, seen live against SQLite `quotes.db`, and for any page past the end)
- the client-side search matched nothing
- the list was still loading, or had failed

**Reproduced first (red).** Three tests were written for those cases before any code changed. All three failed with the reported symptom:

```
× does not ask the user to select a quote when the API returns an empty list
  AssertionError: expected 'Select a quote to see its details.' not to contain 'Select a quote'
× does not ask the user to select a quote when the search matches nothing
  AssertionError: expected 'Select a quote to see its details.' not to contain 'Select a quote'
× does not ask the user to select a quote while the list is loading or has failed
  AssertionError: expected 'Select a quote to see its details.' not to contain 'Select a quote'
```

In that red run other tests failed too, in about 1 ms each. That was a knock-on effect: the loading test failed before it answered its pending request, so the next tests' `httpMock.verify()` cleanup broke. They passed again once the fix was in.

**Fix:** the idle text is now derived state, a `computed()` that reads the list's real state, so no `effect()` is needed:

```ts
readonly detailHint = computed(() => {
  if (this.status() === 'loading') {
    return 'Waiting for quotes to load…';
  }
  if (this.status() === 'success' && this.filteredQuotes().length > 0) {
    return 'Select a quote to see its details.';
  }
  return 'There are no quotes to select.';
});
```

```html
@case ('idle') {
<p class="state" data-testid="detail-idle">{{ detailHint() }}</p>
}
```

| List state                                       | Idle detail panel                    |
| ------------------------------------------------ | ------------------------------------ |
| Loading                                          | "Waiting for quotes to load…"        |
| Loaded with at least one visible row             | "Select a quote to see its details." |
| Empty list / search matches nothing / list error | "There are no quotes to select."     |

**Verified (green):**

```
✓ does not ask the user to select a quote when the API returns an empty list
✓ does not ask the user to select a quote when the search matches nothing
✓ does not ask the user to select a quote while the list is loading or has failed
✓ starts with an idle detail panel and sends no detail request     (normal case still says "Select a quote…")
Tests  31 passed (31)
```

Production build clean; no `any`. The three tests remain as regression guards.

**Not checked live:** the running API was on the 49,999-quote SQL Server database, so the UI couldn't get an empty list from it, and no browser was available. The empty response itself (`[]`) was seen live earlier.

---

## 6. What could break if the API contract changes

`Quote` is a compile-time interface only, so a contract change still compiles and fails at runtime. The unit tests use fixtures of today's shape, so they would keep passing; only a live check would notice.

| Change in QuotesApi                                                      | Effect on the detail feature                                                                                                                 | Loud or silent                          |
| ------------------------------------------------------------------------ | -------------------------------------------------------------------------------------------------------------------------------------------- | --------------------------------------- |
| `GET /api/quotes/{id}` route changes (e.g. `/api/quotes/by-id/{id}`)     | Every detail request returns `404`, and the UI shows "Quote N was not found" for every quote, which wrongly blames the data                  | **Silent and misleading**               |
| Missing quote returns `200 null` or `204` instead of `404`               | `map` produces `success` with `quote: null`, and the template's `d.quote.text` throws → the detail panel breaks                              | Loud                                    |
| Missing quote returns `404` with a ProblemDetails body                   | Still handled: status `404` → not-found (the body is ignored)                                                                                | None                                    |
| Soft-deleted quotes returned (`200`, `isDeleted: true`) instead of `404` | Shown as a normal quote with "Deleted: Yes" (the UI renders the field); the list would also show deleted quotes                              | Visible, but no special handling        |
| A field renamed (e.g. `text` → `quoteText`, `ownerId` → `owner`)         | That `<dd>` renders empty; with `text` renamed, list search also throws in `filteredQuotes`                                                  | Silent (empty fields) / crash on search |
| `createdAt` format changes (e.g. no `Z`, or a local offset)              | `DatePipe` with `'UTC'` shows a shifted time if there's no offset; an unparseable value makes `DatePipe` throw                               | Silent shift / loud                     |
| `createdAt` removed                                                      | `undefined` is falsy → "Unknown"                                                                                                             | Silent                                  |
| `id` becomes a string / GUID                                             | `getQuoteById(id: number)` and `/api/quotes/{id:int}` no longer match; `quote.id === selectedId()` still works at runtime, but the types lie | Compile-level drift                     |
| Detail requires a JWT                                                    | `401` → detail error "returned 401 Unauthorized", list unaffected                                                                            | Loud                                    |
| List wrapped in an envelope `{ items, totalCount }`                      | The list breaks (`@for` over a non-iterable), so no rows can be selected; the detail code is unaffected                                      | Loud                                    |
| Port / API not running                                                   | The proxy returns an empty `500` → "Cannot reach the Quotes API" in whichever panel made the request                                         | Loud (observed live in Assignment 1)    |

**Mitigations (not implemented):** a runtime shape check in `QuoteService` (non-null, required fields present); a live contract test against the running API in CI; treating `200` with an empty body as an error.

---

---

## Appendix: complete diff (`git diff -- Day-13/quotes-ui` against commit `34de5cf`)

```diff
diff --git a/Day-13/quotes-ui/src/app/app.css b/Day-13/quotes-ui/src/app/app.css
index 245c6bb..3e609a6 100644
--- a/Day-13/quotes-ui/src/app/app.css
+++ b/Day-13/quotes-ui/src/app/app.css
@@ -5,7 +5,7 @@
 }

 main {
-  max-width: 720px;
+  max-width: 1080px;
   margin: 0 auto;
   padding: 2rem 1rem;
 }
@@ -30,10 +30,60 @@ main {
 }

 .quotes li {
-  padding: 0.75rem 0;
   border-bottom: 1px solid #d0d7de;
 }

+.layout {
+  display: grid;
+  gap: 1.5rem;
+}
+
+@media (min-width: 800px) {
+  .layout {
+    grid-template-columns: 3fr 2fr;
+    align-items: start;
+  }
+}
+
+.quote-button {
+  display: block;
+  width: 100%;
+  padding: 0.75rem 0.5rem;
+  border: 0;
+  background: none;
+  font: inherit;
+  color: inherit;
+  text-align: left;
+  cursor: pointer;
+}
+
+.quote-button:hover,
+.quote-button.selected {
+  background: #eef4ff;
+}
+
+.detail {
+  position: sticky;
+  top: 1rem;
+  padding: 1rem;
+  border: 1px solid #d0d7de;
+  border-radius: 6px;
+}
+
+.detail h2 {
+  margin-top: 0;
+  font-size: 1.125rem;
+}
+
+dt {
+  font-size: 0.75rem;
+  color: #59636e;
+}
+
+dd {
+  margin: 0 0 0.75rem;
+}
+
 blockquote {
   margin: 0 0 0.25rem;
 }
diff --git a/Day-13/quotes-ui/src/app/app.html b/Day-13/quotes-ui/src/app/app.html
index 02c223d..63188f8 100644
--- a/Day-13/quotes-ui/src/app/app.html
+++ b/Day-13/quotes-ui/src/app/app.html
@@ -12,6 +12,8 @@
     />
   </label>

+  <div class="layout">
+  <section class="list" aria-label="Quotes list">
   @switch (status()) {
     @case ('loading') {
       <p class="state" data-testid="loading">Loading quotes…</p>
@@ -32,8 +34,16 @@
       <ul class="quotes">
         @for (quote of filteredQuotes(); track quote.id) {
           <li data-testid="quote">
-            <blockquote>{{ quote.text }}</blockquote>
-            <span class="author">— {{ quote.author }}</span>
+            <button
+              type="button"
+              class="quote-button"
+              [class.selected]="quote.id === selectedId()"
+              [attr.aria-pressed]="quote.id === selectedId()"
+              (click)="selectQuote(quote.id)"
+            >
+              <blockquote>{{ quote.text }}</blockquote>
+              <span class="author">— {{ quote.author }}</span>
+            </button>
           </li>
         } @empty {
           <li class="state" data-testid="empty">
@@ -57,4 +67,52 @@
       Next
     </button>
   </nav>
+  </section>
+
+  <aside class="detail" aria-label="Quote details" data-testid="detail">
+    <h2>Details</h2>
+    @let d = detail();
+    @switch (d.status) {
+      @case ('idle') {
+        <p class="state" data-testid="detail-idle">{{ detailHint() }}</p>
+      }
+      @case ('loading') {
+        <p class="state" data-testid="detail-loading">Loading quote {{ d.id }}…</p>
+      }
+      @case ('not-found') {
+        <p class="state" data-testid="detail-not-found" role="alert">
+          Quote {{ d.id }} was not found. It may have been deleted.
+        </p>
+      }
+      @case ('error') {
+        <div class="state error" data-testid="detail-error" role="alert">
+          <p>{{ d.message }}</p>
+          <button type="button" (click)="retryDetail()">Retry</button>
+        </div>
+      }
+      @case ('success') {
+        <dl data-testid="detail-quote">
+          <dt>Text</dt>
+          <dd data-testid="detail-text">{{ d.quote.text }}</dd>
+          <dt>Author</dt>
+          <dd data-testid="detail-author">{{ d.quote.author }}</dd>
+          <dt>Id</dt>
+          <dd data-testid="detail-id">{{ d.quote.id }}</dd>
+          <dt>Owner id</dt>
+          <dd data-testid="detail-owner">{{ d.quote.ownerId }}</dd>
+          <dt>Created (UTC)</dt>
+          <dd data-testid="detail-created">
+            @if (d.quote.createdAt) {
+              {{ d.quote.createdAt | date: 'yyyy-MM-dd HH:mm:ss' : 'UTC' }}
+            } @else {
+              Unknown
+            }
+          </dd>
+          <dt>Deleted</dt>
+          <dd data-testid="detail-deleted">{{ d.quote.isDeleted ? 'Yes' : 'No' }}</dd>
+        </dl>
+      }
+    }
+  </aside>
+  </div>
 </main>
diff --git a/Day-13/quotes-ui/src/app/app.spec.ts b/Day-13/quotes-ui/src/app/app.spec.ts
index b23ab5c..1a7c815 100644
--- a/Day-13/quotes-ui/src/app/app.spec.ts
+++ b/Day-13/quotes-ui/src/app/app.spec.ts
@@ -5,8 +5,10 @@ import {
   TestRequest,
   provideHttpClientTesting,
 } from '@angular/common/http/testing';
+import { Observable, Subject, of } from 'rxjs';
 import { App, PAGE_SIZE } from './app';
 import { Quote } from './quote.model';
+import { QuoteService } from './quote.service';

 function quote(id: number, author: string, text: string): Quote {
   return { id, ownerId: '1', author, text, isDeleted: false, createdAt: '2026-01-01T00:00:00Z' };
@@ -235,6 +237,180 @@ describe('App', () => {
     expect(byTestId('page')?.textContent).toContain('Page 1');
   });

+  // ---------------- Detail: GET /api/quotes/{id} ----------------
+
+  function expectDetailRequest(id: number): TestRequest {
+    return httpMock.expectOne((r) => r.method === 'GET' && r.url === `/api/quotes/${id}`);
+  }
+
+  async function loadList(quotes: Quote[] = SAMPLE): Promise<void> {
+    expectPageRequest(1).flush(quotes);
+    await fixture.whenStable();
+  }
+
+  async function clickQuote(index: number): Promise<void> {
+    (allByTestId('quote')[index].querySelector('button') as HTMLButtonElement).click();
+    await fixture.whenStable();
+  }
+
+  it('starts with an idle detail panel and sends no detail request', async () => {
+    await loadList();
+    expect(app.detail()).toEqual({ status: 'idle' });
+    expect(byTestId('detail-idle')?.textContent).toContain('Select a quote');
+    httpMock.expectNone((r) => /\/api\/quotes\/\d+$/.test(r.url));
+  });
+
+  it('does not ask the user to select a quote when the API returns an empty list', async () => {
+    await loadList([]); // GET /api/quotes?page=1&size=10 -> []
+    expect(byTestId('empty')?.textContent).toContain('No quotes on this page.');
+
+    expect(byTestId('detail-idle')?.textContent).not.toContain('Select a quote');
+    expect(byTestId('detail-idle')?.textContent).toContain('There are no quotes to select');
+  });
+
+  it('does not ask the user to select a quote when the search matches nothing', async () => {
+    await loadList();
+    app.searchTerm.set('nothing matches this');
+    await fixture.whenStable();
+
+    expect(byTestId('detail-idle')?.textContent).not.toContain('Select a quote');
+    expect(byTestId('detail-idle')?.textContent).toContain('There are no quotes to select');
+  });
+
+  it('does not ask the user to select a quote while the list is loading or has failed', async () => {
+    expect(byTestId('detail-idle')?.textContent).not.toContain('Select a quote'); // list still loading
+    expectPageRequest(1).flush(
+      { title: 'An unexpected error occurred.', status: 500 },
+      { status: 500, statusText: 'Internal Server Error' },
+    );
+    await fixture.whenStable();
+    expect(byTestId('detail-idle')?.textContent).not.toContain('Select a quote'); // list failed
+  });
+
+  it('selecting a quote requests GET /api/quotes/{id} and shows all of its fields', async () => {
+    await loadList();
+    await clickQuote(1); // Seneca, id 2
+
+    const req = expectDetailRequest(2);
+    expect(req.request.urlWithParams).toBe('/api/quotes/2');
+    expect(byTestId('detail-loading')?.textContent).toContain('Loading quote 2');
+    expect(allByTestId('quote')[1].querySelector('button')?.getAttribute('aria-pressed')).toBe('true');
+
+    req.flush({
+      id: 2, ownerId: '7', author: 'Seneca', text: 'Luck is what happens when preparation meets opportunity.',
+      isDeleted: false, createdAt: '2026-12-18T08:36:49.1738419Z',
+    } satisfies Quote);
+    await fixture.whenStable();
+
+    expect(byTestId('detail-text')?.textContent).toContain('Luck is what happens');
+    expect(byTestId('detail-author')?.textContent).toContain('Seneca');
+    expect(byTestId('detail-id')?.textContent?.trim()).toBe('2');
+    expect(byTestId('detail-owner')?.textContent?.trim()).toBe('7');
+    expect(byTestId('detail-created')?.textContent?.trim()).toBe('2026-12-18 08:36:49');
+    expect(byTestId('detail-deleted')?.textContent?.trim()).toBe('No');
+  });
+
+  it('shows "Unknown" when createdAt is null', async () => {
+    await loadList();
+    await clickQuote(0);
+    expectDetailRequest(1).flush({ ...SAMPLE[0], createdAt: null } satisfies Quote);
+    await fixture.whenStable();
+
+    expect(byTestId('detail-created')?.textContent?.trim()).toBe('Unknown');
+  });
+
+  it('shows a not-found state for 404 (QuotesApi sends no body) and leaves the list alone', async () => {
+    await loadList();
+    await clickQuote(0);
+    expectDetailRequest(1).flush(null, { status: 404, statusText: 'Not Found' });
+    await fixture.whenStable();
+
+    expect(app.detail()).toEqual({ status: 'not-found', id: 1 });
+    expect(byTestId('detail-not-found')?.textContent).toContain('Quote 1 was not found');
+    expect(app.status()).toBe('success');
+    expect(allByTestId('quote').length).toBe(3);
+    expect(byTestId('error')).toBeNull();
+  });
+
+  it('shows a detail error for 500 and retries the same id', async () => {
+    await loadList();
+    await clickQuote(2);
+    expectDetailRequest(3).flush(
+      { title: 'An unexpected error occurred.', status: 500 },
+      { status: 500, statusText: 'Internal Server Error' },
+    );
+    await fixture.whenStable();
+
+    expect(byTestId('detail-error')?.textContent).toContain('returned 500 Internal Server Error');
+    expect(app.status()).toBe('success'); // list unaffected
+
+    (byTestId('detail-error')!.querySelector('button') as HTMLButtonElement).click();
+    await fixture.whenStable();
+    expect(byTestId('detail-loading')).not.toBeNull();
+    expectDetailRequest(3).flush(SAMPLE[2]);
+    await fixture.whenStable();
+    expect(byTestId('detail-author')?.textContent).toContain('Epictetus');
+  });
+
+  it('keeps the list rendered while the detail is loading', async () => {
+    await loadList();
+    await clickQuote(0);
+    const req = expectDetailRequest(1);
+
+    expect(app.detail().status).toBe('loading');
+    expect(app.status()).toBe('success');
+    expect(allByTestId('quote').length).toBe(3);
+    expect(byTestId('loading')).toBeNull();
+    req.flush(SAMPLE[0]);
+  });
+
+  it('keeps the detail rendered while the list loads, and through a list error', async () => {
+    const fullPage = Array.from({ length: PAGE_SIZE }, (_, i) => quote(i + 1, `Author ${i + 1}`, `Text ${i + 1}`));
+    await loadList(fullPage);
+    await clickQuote(0);
+    expectDetailRequest(1).flush(fullPage[0]);
+    await fixture.whenStable();
+
+    app.nextPage();
+    await fixture.whenStable();
+    const page2 = expectPageRequest(2);
+    expect(byTestId('loading')).not.toBeNull(); // list loading...
+    expect(byTestId('detail-author')?.textContent).toContain('Author 1'); // ...detail still shown
+
+    page2.flush({ title: 'An unexpected error occurred.', status: 500 }, { status: 500, statusText: 'Internal Server Error' });
+    await fixture.whenStable();
+    expect(byTestId('error')).not.toBeNull(); // list error...
+    expect(app.detail().status).toBe('success'); // ...detail untouched
+    expect(byTestId('detail-author')?.textContent).toContain('Author 1');
+  });
+
+  it('keeps the selected detail when searching hides its row', async () => {
+    await loadList();
+    await clickQuote(1);
+    expectDetailRequest(2).flush(SAMPLE[1]);
+    await fixture.whenStable();
+
+    app.searchTerm.set('epictetus');
+    await fixture.whenStable();
+    expect(allByTestId('quote').length).toBe(1);
+    expect(byTestId('detail-author')?.textContent).toContain('Seneca');
+  });
+
+  it('race (HTTP): selecting B while A is in flight cancels A and shows B', async () => {
+    await loadList();
+    await clickQuote(0); // A = id 1
+    const reqA = expectDetailRequest(1);
+    await clickQuote(1); // B = id 2
+    const reqB = expectDetailRequest(2);
+
+    expect(reqA.cancelled).toBe(true);
+    reqB.flush(SAMPLE[1]);
+    await fixture.whenStable();
+
+    expect(app.selectedId()).toBe(2);
+    expect(byTestId('detail-author')?.textContent).toContain('Seneca');
+  });
+
   it('logs filtered result changes from an effect', async () => {
     const log = vi.spyOn(console, 'log').mockImplementation(() => {});
     expectPageRequest(1).flush(SAMPLE);
@@ -247,3 +423,75 @@ describe('App', () => {
     log.mockRestore();
   });
 });
+
+// Controlled responses: each detail request is a Subject the test resolves by
+// hand, so responses can arrive in any order (HttpTestingController cannot
+// deliver a response for a request that was already cancelled).
+describe('App detail race with controlled responses', () => {
+  let fixture: ComponentFixture<App>;
+  let app: App;
+  let pending: Map<number, Subject<Quote>>;
+
+  const detailText = (testId: string) =>
+    (fixture.nativeElement as HTMLElement).querySelector(`[data-testid="${testId}"]`)?.textContent ?? '';
+
+  beforeEach(async () => {
+    pending = new Map<number, Subject<Quote>>();
+    const stub: Pick<QuoteService, 'getQuotes' | 'getQuoteById'> = {
+      getQuotes: (): Observable<Quote[]> => of(SAMPLE),
+      getQuoteById: (id: number): Observable<Quote> => {
+        const response = new Subject<Quote>();
+        pending.set(id, response);
+        return response;
+      },
+    };
+    TestBed.configureTestingModule({
+      imports: [App],
+      providers: [{ provide: QuoteService, useValue: stub }],
+    });
+    fixture = TestBed.createComponent(App);
+    app = fixture.componentInstance;
+    await fixture.whenStable();
+  });
+
+  function respond(id: number): void {
+    const response = pending.get(id)!;
+    response.next(SAMPLE.find((q) => q.id === id)!);
+    response.complete();
+  }
+
+  it('B responds first, A responds afterwards: the UI keeps showing B', async () => {
+    app.selectQuote(1); // A
+    app.selectQuote(2); // B, before A answered
+    await fixture.whenStable();
+    expect(detailText('detail-loading')).toContain('Loading quote 2');
+
+    respond(2); // B first
+    await fixture.whenStable();
+    expect(detailText('detail-author')).toContain('Seneca');
+
+    respond(1); // A afterwards: must be ignored
+    await fixture.whenStable();
+    expect(app.detail()).toEqual({ status: 'success', quote: SAMPLE[1] });
+    expect(detailText('detail-author')).toContain('Seneca');
+    expect(detailText('detail-author')).not.toContain('Marcus Aurelius');
+  });
+
+  it('a late error for A cannot replace a successful B', async () => {
+    app.selectQuote(1);
+    app.selectQuote(2);
+    respond(2);
+    pending.get(1)!.error(new Error('late failure for A'));
+    await fixture.whenStable();
+
+    expect(app.detail().status).toBe('success');
+    expect(detailText('detail-author')).toContain('Seneca');
+  });
+
+  it('A responds while still the latest selection: A is shown (no over-cancelling)', async () => {
+    app.selectQuote(1);
+    respond(1);
+    await fixture.whenStable();
+    expect(detailText('detail-author')).toContain('Marcus Aurelius');
+  });
+});
diff --git a/Day-13/quotes-ui/src/app/app.ts b/Day-13/quotes-ui/src/app/app.ts
index b862763..79acb22 100644
--- a/Day-13/quotes-ui/src/app/app.ts
+++ b/Day-13/quotes-ui/src/app/app.ts
@@ -1,14 +1,28 @@
+import { DatePipe } from '@angular/common';
 import { HttpErrorResponse } from '@angular/common/http';
 import { ChangeDetectionStrategy, Component, computed, effect, inject, signal } from '@angular/core';
+import { toSignal } from '@angular/core/rxjs-interop';
+import { Observable, Subject, catchError, map, of, startWith, switchMap } from 'rxjs';
 import { Quote } from './quote.model';
 import { QuoteService } from './quote.service';

 export type LoadStatus = 'loading' | 'success' | 'error';

+// State of the detail panel, independent of the list's LoadStatus.
+export type DetailState =
+  | { status: 'idle' }
+  | { status: 'loading'; id: number }
+  | { status: 'success'; quote: Quote }
+  | { status: 'not-found'; id: number }
+  | { status: 'error'; id: number; message: string };
+
 export const PAGE_SIZE = 10;

+const IDLE_DETAIL: DetailState = { status: 'idle' };
+
 @Component({
   selector: 'app-root',
+  imports: [DatePipe],
   templateUrl: './app.html',
   styleUrl: './app.css',
   changeDetection: ChangeDetectionStrategy.OnPush,
@@ -45,6 +59,34 @@ export class App {
   readonly hasNextPage = computed(() => this.quotes().length === PAGE_SIZE);
   readonly hasPreviousPage = computed(() => this.page() > 1);

+  // Text for the idle detail panel. Only invite a selection when there is a
+  // visible row to select: not for an empty page, an empty search result,
+  // or while the list is loading or has failed.
+  readonly detailHint = computed(() => {
+    if (this.status() === 'loading') {
+      return 'Waiting for quotes to load…';
+    }
+    if (this.status() === 'success' && this.filteredQuotes().length > 0) {
+      return 'Select a quote to see its details.';
+    }
+    return 'There are no quotes to select.';
+  });
+
+  // ---- Detail (GET /api/quotes/{id}) ----
+  // The id the user selected last; drives the row highlight.
+  readonly selectedId = signal<number | null>(null);
+  // A Subject (not toObservable(selectedId)) so selecting the same id again,
+  // or Retry, always emits: a signal ignores a value equal to the current one.
+  private readonly selection$ = new Subject<number>();
+
+  // switchMap unsubscribes from the previous detail request as soon as a new
+  // id is selected. HttpClient aborts that request, so a slower, older
+  // response (or error) can never overwrite the latest selection.
+  readonly detail = toSignal(
+    this.selection$.pipe(switchMap((id) => this.loadDetail(id))),
+    { initialValue: IDLE_DETAIL },
+  );
+
   constructor() {
     // Side effect: fetch the current page whenever page() (or reload) changes.
     // onCleanup cancels the previous request, so a slow older response can
@@ -91,6 +133,37 @@ export class App {
   retry(): void {
     this.reload.update((n) => n + 1);
   }
+
+  selectQuote(id: number): void {
+    this.selectedId.set(id);
+    this.selection$.next(id);
+  }
+
+  retryDetail(): void {
+    const id = this.selectedId();
+    if (id !== null) {
+      this.selection$.next(id);
+    }
+  }
+
+  private loadDetail(id: number): Observable<DetailState> {
+    return this.quoteService.getQuoteById(id).pipe(
+      map((quote): DetailState => ({ status: 'success', quote })),
+      catchError((error: unknown) => of(toDetailError(id, error))),
+      startWith<DetailState>({ status: 'loading', id }),
+    );
+  }
+}
+
+function toDetailError(id: number, error: unknown): DetailState {
+  if (error instanceof HttpErrorResponse) {
+    // 404: unknown id or soft-deleted quote (QuotesApi returns no body).
+    if (error.status === 404) {
+      return { status: 'not-found', id };
+    }
+    return { status: 'error', id, message: describeError(error) };
+  }
+  return { status: 'error', id, message: 'Unexpected error while loading the quote.' };
 }

 function describeError(error: HttpErrorResponse): string {
diff --git a/Day-13/quotes-ui/src/app/quote.service.spec.ts b/Day-13/quotes-ui/src/app/quote.service.spec.ts
index 58fa5f5..7aa96b8 100644
--- a/Day-13/quotes-ui/src/app/quote.service.spec.ts
+++ b/Day-13/quotes-ui/src/app/quote.service.spec.ts
@@ -32,4 +32,20 @@ describe('QuoteService', () => {

     expect(received).toEqual(response);
   });
+
+  it('GETs /api/quotes/{id} for one quote', () => {
+    const response: Quote = {
+      id: 300002, ownerId: '1', author: 'Ada Achebe', text: 'Patience is the beginning of wisdom. #0',
+      isDeleted: false, createdAt: '2026-12-18T08:36:49.1738419Z',
+    };
+    let received: Quote | undefined;
+
+    service.getQuoteById(300002).subscribe((quote) => (received = quote));
+
+    const req = httpMock.expectOne('/api/quotes/300002');
+    expect(req.request.method).toBe('GET');
+    req.flush(response);
+
+    expect(received).toEqual(response);
+  });
 });
diff --git a/Day-13/quotes-ui/src/app/quote.service.ts b/Day-13/quotes-ui/src/app/quote.service.ts
index 19a1ce8..c6c8a73 100644
--- a/Day-13/quotes-ui/src/app/quote.service.ts
+++ b/Day-13/quotes-ui/src/app/quote.service.ts
@@ -17,4 +17,10 @@ export class QuoteService {
     const params = new HttpParams().set('page', page).set('size', size);
     return this.http.get<Quote[]>(this.baseUrl, { params });
   }
+
+  // GET /api/quotes/{id} returns one quote, or 404 with no body when the id
+  // does not exist or the quote is soft-deleted (global query filter).
+  getQuoteById(id: number): Observable<Quote> {
+    return this.http.get<Quote>(`${this.baseUrl}/${id}`);
+  }
 }
```
