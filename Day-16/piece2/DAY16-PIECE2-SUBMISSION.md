# Day 16 – Piece 2: Angular Signals State Management

Project: `Day-16/piece2/quotes-ui/`, copied from `Day-16/quotes-ui/` without `node_modules`, `.angular` or `dist`. Branch `day-16`. Nothing was committed or pushed. The original `Day-16/quotes-ui/` and `DAY16-SUBMISSION.md` are byte-identical to before (checked with md5 over all 56 files). No backend change.

---

## 1. The brief given to the agent

### 1. Project Setup

- Create `Day-16/piece2/quotes-ui/`.
- Copy my existing `Day-16/quotes-ui/` project into it.
- Do not copy `node_modules`, `.angular` or `dist`.
- Do not modify the original Day-16 project or previous assignments.
- Work only inside `Day-16/piece2/`.
- Use the existing `day-16` branch. Do not commit or push.

### 2. Implement Signal-Based State Management

Use the Quotes feature to implement state management with Angular Signals.

My actual Week-1 API runs at `http://localhost:5130`.

Endpoints:

- `GET /api/quotes?page=1&size=10` – returns a plain JSON array.
- `GET /api/quotes/{id}` – gets one quote.
- `POST /api/quotes` – creates a quote.

Quote fields: `id`, `author`, `text`, `ownerId`, `isDeleted`, `createdAt`.

Requirements:

- Create a dedicated `QuotesStore` service.
- Use `signal()` and `computed()` appropriately.
- Manage quotes, loading, error, empty and selected quote states.
- Reuse the existing `QuoteService`, models and interceptors.
- Keep HTTP requests inside `QuoteService`, not components.
- Connect the existing Quotes components to the store.
- Handle API errors, repeated requests and outdated responses correctly.

After this store all the results in submission.md of what all files changed and what code is added .
add testcases necessary for testing this functionalities .

Use the actual Week-1 API contract. Do not invent endpoints or modify the backend.

Do not fabricate test or verification results. Keep all changes inside Piece 2.

---

## 2. The store, and when to adopt NgRx

### 2.1 Files changed (all under `Day-16/piece2/quotes-ui/src/app/`)

| File                              | Change                                                                                                                                                           |
| --------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `quotes/quotes.store.ts`          | **New.** `QuotesStore`: all Quotes state as signals                                                                                                              |
| `quotes/quotes.store.spec.ts`     | **New.** 30 tests for the store                                                                                                                                  |
| `quotes/quotes-page.ts`, `.html`  | List page now reads `store.*` and calls store methods; its own signals, `computed`s and HTTP calls were removed. Page number still comes from the URL (`?page=`) |
| `quotes/quote-detail.ts`, `.html` | Detail page now turns `:id` into `store.selectQuote(id)` / `store.selectInvalid(raw)` and renders `store.selected()`; its own request pipeline was removed       |
| `quotes/quotes-page.spec.ts`      | Reads state from `page.store`; two tests that wrote component signals directly now go through store methods                                                      |
| `app.spec.ts`                     | +1 router-level test for the bug in section 3.3                                                                                                                  |

Reused unchanged: `QuoteService` (the only place that calls `HttpClient`), the `Quote` model, the interceptor chain (auth → error → retry), `ApiError`, `parseQuoteId`, the routes, the guard, `CreateQuoteForm` (still does the POST through `QuoteService`, then emits `created`, which calls `store.quoteCreated()`).

### 2.2 `quotes/quotes.store.ts`

```ts
import { Injectable, computed, inject, signal } from "@angular/core";
import { Subscription } from "rxjs";
import { API_ERROR_MESSAGES, ApiError } from "../core/http/api-error";
import { Quote } from "../quote.model";
import { QuoteService } from "../quote.service";

export const PAGE_SIZE = 10;

// State of the quotes list (GET /api/quotes?page=&size=).
// 'idle' = nothing asked for yet.
export type ListStatus = "idle" | "loading" | "success" | "error";

// State of the selected quote (GET /api/quotes/{id}). 'invalid' never
// reaches the API: the route parameter was not a quote id.
export type SelectedState =
  | { status: "none" }
  | { status: "invalid"; raw: string }
  | { status: "loading"; id: number }
  | { status: "success"; quote: Quote }
  | { status: "not-found"; id: number }
  | { status: "error"; id: number; message: string };

// One place for the Quotes feature's state, built from Angular signals.
//
// - Components read the readonly signals and call the methods; they never
//   write state themselves and never call HttpClient.
// - HTTP stays in QuoteService. Errors arrive as ApiError (errorInterceptor),
//   GETs are retried by retryInterceptor, the token is added by authInterceptor.
// - providedIn 'root': the state outlives the pages, so going list -> detail
//   -> back shows the last page and search at once.
//
// Outdated responses: each list or detail request is a Subscription. Starting
// a new one unsubscribes the previous one, which makes HttpClient abort it, so
// an older response can never overwrite newer state.
//
// Repeated requests: asking for something that is already being fetched sends
// nothing. Asking again for a page or quote that is already on screen shows it
// at once (no "Loading…") and checks it with one background request, because
// the data can change elsewhere: POST adds quotes, DELETE /api/quotes/{id}
// soft-deletes one (GET by id then answers 404).
@Injectable({ providedIn: "root" })
export class QuotesStore {
  private readonly quoteService = inject(QuoteService);

  // ---- Writable state: private, changed only by the methods below ----
  private readonly _quotes = signal<Quote[]>([]);
  private readonly _page = signal(1);
  private readonly _status = signal<ListStatus>("idle");
  private readonly _error = signal<string | null>(null);
  private readonly _searchTerm = signal("");
  private readonly _selected = signal<SelectedState>({ status: "none" });

  private listRequest: Subscription | null = null;
  private listInFlight = false;
  private detailRequest: Subscription | null = null;
  private detailInFlightId: number | null = null;

  // ---- Read-only state for components ----
  readonly quotes = this._quotes.asReadonly();
  readonly page = this._page.asReadonly();
  readonly status = this._status.asReadonly();
  readonly error = this._error.asReadonly();
  readonly searchTerm = this._searchTerm.asReadonly();
  readonly selected = this._selected.asReadonly();

  // ---- Derived state ----
  readonly loading = computed(
    () => this._status() === "loading" || this._status() === "idle",
  );
  // Empty only after a successful load: not while loading, not after an error.
  readonly empty = computed(
    () => this._status() === "success" && this._quotes().length === 0,
  );

  // Search is client-side over the loaded page: the API has no search parameter.
  readonly filteredQuotes = computed(() => {
    const term = this._searchTerm().trim().toLowerCase();
    const quotes = this._quotes();
    if (!term) {
      return quotes;
    }
    return quotes.filter(
      (q) =>
        q.author.toLowerCase().includes(term) ||
        q.text.toLowerCase().includes(term),
    );
  });

  // The API returns no total count, so a full page is the only hint that
  // another page may exist.
  readonly hasNextPage = computed(
    () => this._status() === "success" && this._quotes().length === PAGE_SIZE,
  );
  readonly hasPreviousPage = computed(() => this._page() > 1);

  // The selected quote itself, or null while loading / on error.
  readonly selectedQuote = computed(() => {
    const selected = this._selected();
    return selected.status === "success" ? selected.quote : null;
  });

  // ---- List ----

  // Show page N. Already being fetched: nothing is sent. Already on screen:
  // it stays, and one background request checks it.
  loadPage(page: number): void {
    if (page === this._page()) {
      if (this.listInFlight) {
        return;
      }
      if (this._status() === "success") {
        this.fetchPage(page, { background: true });
        return;
      }
    }
    this.fetchPage(page, { background: false });
  }

  // Ask the API again for the current page, showing "Loading…" (Retry
  // button, after a create).
  reload(): void {
    this.fetchPage(this._page(), { background: false });
  }

  setSearchTerm(term: string): void {
    this._searchTerm.set(term);
  }

  // A quote was created (POST /api/quotes, in CreateQuoteForm): the list on
  // screen is out of date.
  quoteCreated(): void {
    this.reload();
  }

  // ---- Selected quote ----

  // Show quote `id`. Already being fetched: nothing is sent. Already on
  // screen: it stays, and one background request checks it.
  selectQuote(id: number): void {
    if (this.detailInFlightId === id) {
      return;
    }
    const selected = this._selected();
    this.fetchQuote(id, {
      background: selected.status === "success" && selected.quote.id === id,
    });
  }

  // Retry button on the detail page: ask again for the same id.
  retrySelected(): void {
    const selected = this._selected();
    if (selected.status === "error" || selected.status === "not-found") {
      this.fetchQuote(selected.id, { background: false });
    }
  }

  // The route parameter is not a quote id: cancel any pending request and
  // show why, without calling the API.
  selectInvalid(raw: string): void {
    this.cancelDetail();
    this._selected.set({ status: "invalid", raw });
  }

  // ---- Requests ----

  // background: keep what is on screen while asking; only a successful
  // answer replaces it.
  private fetchPage(
    page: number,
    { background }: { background: boolean },
  ): void {
    this.listRequest?.unsubscribe(); // aborts an older page request
    this._page.set(page);
    if (!background) {
      this._status.set("loading");
      this._error.set(null);
    }
    this.listInFlight = true;
    this.listRequest = this.quoteService.getQuotes(page, PAGE_SIZE).subscribe({
      next: (quotes) => {
        this.listInFlight = false;
        this._quotes.set(quotes);
        this._error.set(null);
        this._status.set("success");
      },
      error: (error: unknown) => {
        this.listInFlight = false;
        if (background) {
          return; // the check failed: keep the list on screen
        }
        this._quotes.set([]);
        this._error.set(messageFor(error));
        this._status.set("error");
      },
    });
  }

  // background: keep the quote on screen while asking. A 404 still replaces
  // it (the quote was deleted); any other failure keeps it.
  private fetchQuote(
    id: number,
    { background }: { background: boolean },
  ): void {
    this.cancelDetail(); // aborts the request for the previous id
    if (!background) {
      this._selected.set({ status: "loading", id });
    }
    this.detailInFlightId = id;
    this.detailRequest = this.quoteService.getQuoteById(id).subscribe({
      next: (quote) => {
        this.detailInFlightId = null;
        this._selected.set({ status: "success", quote });
      },
      error: (error: unknown) => {
        this.detailInFlightId = null;
        // 404: unknown id or soft-deleted quote (QuotesApi returns no body).
        if (error instanceof ApiError && error.kind === "not-found") {
          this._selected.set({ status: "not-found", id });
        } else if (!background) {
          this._selected.set({
            status: "error",
            id,
            message: messageFor(error),
          });
        }
      },
    });
  }

  private cancelDetail(): void {
    this.detailRequest?.unsubscribe();
    this.detailRequest = null;
    this.detailInFlightId = null;
  }
}

// The friendly message from errorInterceptor. Never the raw response body.
function messageFor(error: unknown): string {
  return error instanceof ApiError ? error.message : API_ERROR_MESSAGES.unknown;
}
```

### 2.3 How the components use it

`quotes-page.ts` (list): the URL decides the page, the store decides whether a request is needed.

```ts
readonly store = inject(QuotesStore);

private readonly urlPage = toSignal(
  this.route.queryParamMap.pipe(map((params) => parsePage(params.get('page')))),
  { requireSync: true },
);

constructor() {
  // untracked: loadPage() reads the store's own signals; tracked here they
  // would re-run this effect on every status change.
  effect(() => {
    const page = this.urlPage();
    untracked(() => this.store.loadPage(page));
  });
}
```

The template reads `store.loading()`, `store.status()`, `store.error()`, `store.filteredQuotes()`, `store.empty()`, `store.searchTerm()`, `store.hasNextPage()`, `store.page()`. The search box calls `store.setSearchTerm(...)`, Retry calls `store.reload()`, `(created)` calls `store.quoteCreated()`.

`quote-detail.ts` (lazy detail):

```ts
readonly store = inject(QuotesStore);

constructor() {
  // paramMap, not a snapshot: the component is reused when only :id changes.
  inject(ActivatedRoute)
    .paramMap.pipe(takeUntilDestroyed())
    .subscribe((params) => {
      const raw = params.get('id') ?? '';
      const id = parseQuoteId(raw);
      if (id === null) {
        this.store.selectInvalid(raw); // no API request
      } else {
        this.store.selectQuote(id);
      }
    });
}

retry(): void {
  this.store.retrySelected();
}
```

The template switches on `store.selected().status`: `invalid`, `loading`, `not-found`, `error` (with Retry), `success`.

### 2.4 Why it is built this way

- **`signal()` for facts, `computed()` for anything derived.** Writable state is six signals: quotes, page, status, error, search term, selected. `loading`, `empty`, `filteredQuotes`, `hasNextPage`, `hasPreviousPage` and `selectedQuote` are `computed`, so they can never disagree with the facts.
- **Writable signals are private.** Components get `asReadonly()` views and must use methods. That is why two old tests had to change: they wrote list data directly, which is no longer possible.
- **`empty` is not `quotes.length === 0`.** While loading or after an error the array is also empty; showing "No quotes" then would be wrong. `empty` is true only after a successful load.
- **Selected quote is one union type** instead of separate `loading`/`error`/`quote` signals, so impossible combinations (loading _and_ error) cannot exist.
- **Outdated responses:** each request is a `Subscription`; a new one unsubscribes the old one, and HttpClient aborts it. A late answer for page 1 or quote 1 can't overwrite page 2 or quote 2.
- **Repeated requests:** a request already in flight is never sent twice. Revisiting something already on screen shows it at once and sends one background check (section 3.3 explains why).
- **`providedIn: 'root'`:** the state outlives the pages, so Back from a detail shows the list immediately.

### 2.5 When this would not be enough, and when I'd pick NgRx

This store is a single service with private signals and a handful of methods. It is enough while:

- one feature (quotes) owns its state, and only a few components read it;
- the actions are simple: load a page, select a quote, search, reload after create;
- one developer can read the whole store in a few minutes.

**It becomes insufficient when:**

1. **Several features share and change the same data.** For example collections (`/api/collections`), authors (`/api/authors/quotes`) and recommendations (`/api/quotes/{id}/recommendations`) all show quotes. Deleting a quote should update all of them. With services, each one starts calling the others and the update rules get scattered.
2. **You need to know _why_ the state changed.** Today a bug report like "the list went empty" means reading code. With many async flows (create, delete, refresh, paging, retries) you want each change recorded as a named event you can replay.
3. **Caching per id or per page.** Keeping many pages and many quotes, with "refresh after N seconds" and "update this item everywhere", is entity management. Writing that by hand in a service is where bugs come from.
4. **Optimistic updates with rollback.** For example "remove the quote now, put it back if DELETE fails". That needs a clear history of what was changed.
5. **A larger team.** Several people editing one big service step on each other; a fixed structure (state, methods, effects in agreed places) keeps it consistent.

**Which one:**

- **NgRx SignalStore**: the next step for this app. It's still signals (same `computed`, same template code), but it gives structure: `withState`, `withComputed`, `withMethods`, `rxMethod` for requests with built-in `switchMap` cancellation, and `withEntities` for per-id caching. I'd move to it as soon as point 1 or 3 happens, because the change from this service is small.
- **NgRx Store (actions, reducers, effects, selectors)**: when point 2, 4 or 5 matters: many features, a team, and the need for Redux DevTools time travel and an action log. It costs more boilerplate, so I wouldn't use it for one feature with three endpoints.

**For this assignment the plain signal service is the right size:** one feature, three endpoints, no shared entities.

---

## 3. Verification

**Automated results and manual browser results are kept separate below.**

### 3.1 Automated tests: `npx ng test --watch=false`: 240 passed, 0 failed (14 files)

| Spec                                                                                                                             | Tests | Notes                                                                                                                                                                     |
| -------------------------------------------------------------------------------------------------------------------------------- | ----- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| `quotes/quotes.store.spec.ts` (new)                                                                                              | 30    | Real `QuoteService` + real interceptor chain, only the network faked (retries off). Plus a second describe with hand-controlled responses to answer requests in any order |
| `app.spec.ts`                                                                                                                    | 24    | +1: real routes, list → detail → list → same detail, background 404 → "not found"                                                                                         |
| `quotes/quotes-page.spec.ts`                                                                                                     | 26    | Now reads state from the store                                                                                                                                            |
| `quotes/quote-detail.spec.ts`                                                                                                    | 34    | Unchanged tests, all pass with the store underneath (invalid ids, 404, 500 + Retry, races)                                                                                |
| Others (guard 18, auth 21, sign-in 6, app.http 7, view-transitions 5, interceptors 24, create form 28, validators 15, service 2) | 126   | Unchanged                                                                                                                                                                 |

Baseline before any change: 209/209. 209 + 30 + 1 = 240.

**What the store tests cover:**

| Area               | Tests                                                                                                                                                                                                                                                                         |
| ------------------ | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Initial state      | idle counts as loading, not empty, nothing selected, no request                                                                                                                                                                                                               |
| List load          | `GET /api/quotes?page=1&size=10`, loading → success                                                                                                                                                                                                                           |
| Empty              | `[]` is empty; loading and error are not                                                                                                                                                                                                                                      |
| Errors             | 500 shows the friendly `ApiError` message, never the body; network error shows "Cannot reach…"; `reload()` recovers and clears the error                                                                                                                                      |
| Repeated requests  | three `loadPage(1)` while loading → one request; three `selectQuote(1)` while loading → one request; after an error, asking again does send                                                                                                                                   |
| Revisit            | page or quote already on screen: no "Loading…", one background request; new data replaces it; a failed check (503/500) keeps what is shown; a 404 check shows "not found"                                                                                                     |
| Outdated responses | page 2 cancelled when page 1 is asked for; quote 1 cancelled when 2 selected; late success **and** late error for the old page/quote ignored; `selectInvalid` cancels and a late answer can't bring the old quote back; background check cancelled by selecting another quote |
| Derived            | `filteredQuotes` follows search term and data; `hasNextPage` only for a full page that finished loading (and **off while the next page loads**); `hasPreviousPage`                                                                                                            |
| Independence       | list error doesn't touch the selected quote, and vice versa                                                                                                                                                                                                                   |
| Create             | `quoteCreated()` reloads the current page                                                                                                                                                                                                                                     |

**Mutation check.** I broke the store on purpose, one change at a time, to prove the tests notice. The source was restored after each (md5 identical).

| Change to `quotes.store.ts`                                  | Tests failing |
| ------------------------------------------------------------ | ------------- |
| Loaded quote never re-checked (**the section 3.3 bug back**) | 4             |
| Loaded page never re-checked (list version of the bug)       | 2             |
| Background check shows "Loading…"                            | 2             |
| Background 500 replaces the quote with an error              | 1             |
| List: older request not cancelled                            | 4             |
| Detail: previous id not cancelled                            | 9             |
| List: no dedupe of in-flight request                         | 2             |
| Detail: no dedupe of in-flight request                       | 2             |
| `empty` true while loading                                   | 2             |
| Error not cleared on reload                                  | 1             |
| 404 treated as a generic error                               | 4             |
| Raw response body shown as message                           | 2             |
| `hasNextPage` ignores status                                 | 1             |
| Same page never asked again (also breaks the first load)     | 53            |

**Two problems in my own tests, found by this check and fixed:**

- `hasNextPage ignores status` first **survived** (0 failures). Nothing tested Next during loading, where a double click would skip a page. An assertion was added; it now fails as it should.
- One failing assertion first showed up as **17** failures. A failed test left a request open, `httpMock.verify()` threw in `afterEach`, TestBed was not reset, and every later test failed with "Cannot configure the test module". `afterEach` now resets in a `finally`.

### 3.2 Production build: `npx ng build`

Succeeded, no warnings:

```
Initial chunk files | Names         |  Raw size | Estimated transfer size
chunk-RS4IDYSJ.js   | -             | 280.43 kB |                76.70 kB
main-ULOIGN2Q.js    | main          |  86.36 kB |                21.56 kB
styles-D6A7N2YK.css | styles        |   1.57 kB |               493 bytes
                    | Initial total | 368.35 kB |                98.75 kB
Lazy chunk files    | Names         |  Raw size | Estimated transfer size
chunk-3RQWMPU7.js   | quote-detail  |   3.60 kB |                 1.40 kB
```

The detail page is still lazy-loaded. The store is in the shared initial chunk, because the eager list page uses it too.

### 3.3 Manual browser verification

**Setup:**

- Started the real Week-1 QuotesApi (`Day-12/piece2`) on `localhost:5130`, with 9 existing quotes.
- Started the Angular application using `ng serve --configuration production` on port 4317 with the `/api` proxy.
- Verified the application through the browser, checking the UI behaviour and corresponding API requests in Chrome DevTools Network.
- **Read-only verification:** Only login, GET requests and logout were performed. No POST or DELETE requests were sent, so the database remained unchanged.

**Full flow, checked in the browser:**

| Step                       | Observed                                                                                           |
| -------------------------- | -------------------------------------------------------------------------------------------------- |
| Sign in                    | `POST /api/auth/login` returned 200, redirected to `/quotes`; list GET returned 200 with 9 quotes. |
| Search "jobs"              | No API request; 2 matching quotes displayed out of 9.                                              |
| Open first quote           | `/quotes/3` loaded successfully; displayed "Stay hungry, stay foolish. — Steve Jobs".              |
| Back to list               | Cached list appeared immediately without a loading state; a background GET refreshed it.           |
| Open the same quote again  | Cached detail appeared immediately; a background GET refreshed it.                                 |
| Browser Back, open quote 4 | Displayed "Loading quote 4…" rather than the previous quote 3; then loaded quote 4 successfully.   |
| `/quotes/abc`              | Displayed an invalid quote ID message; no API request was sent.                                    |
| `/quotes/99999`            | GET returned 404; displayed "Quote 99999 was not found. It may have been deleted."                 |
| Sign out                   | Redirected to `/login`.                                                                            |

### 3.4 One real bug found and fixed

### Bug Identified and Fixed: Stale Quote Data After Deletion

**Problem:** I noticed that a quote deleted from another tab or through Swagger continued to appear in my application as if it still existed.

**Where:** `QuotesStore`, in the `selectQuote(id)` and `loadPage(page)` methods.

**My observation and reasoning:**

While reviewing the store implementation, I noticed that it skipped API requests whenever the requested quote or list was already cached with a successful status.

Since the store uses `providedIn: 'root'`, the cached data remains available throughout the browser tab's lifetime.

I checked the actual Week-1 API and found that `DELETE /api/quotes/{id:int}` performs a soft delete. After deletion, `GET /api/quotes/{id:int}` returns an empty 404 response.

I realised that the store could therefore display deleted quotes indefinitely without checking the backend.

**How I approached the fix:**

I asked Claude to write a unit test for this scenario first: when a quote is deleted elsewhere, revisiting its detail page should make another API request and display the not-found message.

The test initially failed because the store did not send a new GET request for an already cached quote.

I then instructed Claude to fix the caching behaviour according to the expected API response.

**Fix implemented:**

- Previously cached data remains visible while a background request checks for updates.
- A successful response replaces the cached data.
- A 404 displays the appropriate not-found message.
- Other API failures retain the cached data instead of unnecessarily replacing it with an error screen.
- Requests already in progress are not duplicated.

**Verification:**

- The initially failing regression test passed after the fix.
- Five additional revisit tests and a router-level test were added.
- Reverting the fix caused four tests to fail.
- Browser verification confirmed that revisiting `/quotes/3` after deletion triggered `GET /api/quotes/3` and displayed: "Quote 3 was not found. It may have been deleted."

## **Trade-off:** Revisiting a cached quote or list now triggers a background GET request. This keeps the displayed data reasonably fresh while avoiding duplicate requests that are already in progress.

## 4. What breaks if the API endpoint or quote id / response fields change

The contract today (checked in `QuoteExtensions.cs`):

- `GET /api/quotes?page=&size=` returns a plain array (no total), `size` 1–100.
- `GET /api/quotes/{id:int}` returns one quote or an empty 404 (missing or soft-deleted).
- `POST /api/quotes` returns 201 with the quote.
- Fields: `id` (int), `ownerId`, `author`, `text`, `isDeleted`, `createdAt`.

| Change                                                                   | What breaks                                                                                                                                                                                                                                           | Where to fix                                                                    | Do the unit tests catch it?                                                                        |
| ------------------------------------------------------------------------ | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------- | -------------------------------------------------------------------------------------------------- |
| **Detail path changes** (e.g. `/api/v2/quotes/{id}`)                     | Every detail shows "not found" (old path 404s); the background check then turns every cached quote into "not found" too. If the prefix isn't `/api/`, `authInterceptor` stops sending the token and the dev proxy stops forwarding                    | `QuoteService.baseUrl`, `proxy.conf.json`, `authInterceptor`                    | **No**: specs fake `/api/quotes/...`. Only the browser or tests against the real API would show it |
| **List returns an object** (e.g. `{ items, total }`) instead of an array | `_quotes.set(object)`: `filteredQuotes` calls `.filter` on an object and throws; the list never renders                                                                                                                                               | `QuoteService.getQuotes` (map to `items`); then `hasNextPage` could use `total` | No; recorded responses are arrays                                                                  |
| **Paging parameter names change** (`pageNumber`, `pageSize`)             | The API ignores them and uses its defaults: every page shows page 1, and Next loops forever on the same 10 quotes                                                                                                                                     | `QuoteService.getQuotes`                                                        | No; tests match the params the client sends, not what the API accepts                              |
| **`size` limit drops below 10**                                          | 400 validation problem → list error state                                                                                                                                                                                                             | `PAGE_SIZE`                                                                     | No                                                                                                 |
| **`id` becomes a GUID or string**                                        | `parseQuoteId` rejects every real id: "not a valid quote id" and **no request**. `detailInFlightId: number`, `SelectedState.id`, `quote.id === id` all assume numbers                                                                                 | `quote-id.ts`, `Quote.id`, `SelectedState`, store comparisons                   | Partly: TypeScript flags the number types once the model changes                                   |
| **`id` renamed** (e.g. `quoteId`)                                        | No compile error (JSON isn't checked at runtime). `quote.id` is `undefined`: list links become `/quotes/undefined` (shown as invalid), `track quote.id` breaks, and `selected.quote.id === id` is never true, so every revisit shows "Loading…" again | `Quote` model, or a mapping in `QuoteService`                                   | No                                                                                                 |
| **`author` / `text` renamed**                                            | `filteredQuotes` calls `.toLowerCase()` on `undefined` and throws as soon as you search; list and detail show blanks                                                                                                                                  | `Quote` model / mapping                                                         | No                                                                                                 |
| **Deleted quotes return 200 with `isDeleted: true`** instead of 404      | The background check would keep showing a deleted quote as "success" (the fix relies on the 404)                                                                                                                                                      | `fetchQuote`: treat `isDeleted` as not-found                                    | No                                                                                                 |
| **404 starts carrying a body**                                           | Nothing; not-found is decided by status (`ApiError.kind`)                                                                                                                                                                                             | –                                                                               | Yes, by status                                                                                     |

**Summary:**

- Endpoint paths live only in `QuoteService`.
- The id's type is assumed in `parseQuoteId`, the `Quote` model and the store's comparisons.
- Field names are used by the store's `filteredQuotes` and by the templates.
- The specs fake the API, so path and field-name changes need a test against the real Week-1 API, or the browser, to be caught.

---
