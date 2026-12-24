import { Injectable, computed, inject, signal } from '@angular/core';
import { Subscription } from 'rxjs';
import { API_ERROR_MESSAGES, ApiError } from '../core/http/api-error';
import { Quote } from '../quote.model';
import { QuoteService } from '../quote.service';

export const PAGE_SIZE = 10;

// State of the quotes list (GET /api/quotes?page=&size=).
// 'idle' = nothing asked for yet.
export type ListStatus = 'idle' | 'loading' | 'success' | 'error';

// State of the selected quote (GET /api/quotes/{id}). 'invalid' never
// reaches the API: the route parameter was not a quote id.
export type SelectedState =
  | { status: 'none' }
  | { status: 'invalid'; raw: string }
  | { status: 'loading'; id: number }
  | { status: 'success'; quote: Quote }
  | { status: 'not-found'; id: number }
  | { status: 'error'; id: number; message: string };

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
@Injectable({ providedIn: 'root' })
export class QuotesStore {
  private readonly quoteService = inject(QuoteService);

  // ---- Writable state: private, changed only by the methods below ----
  private readonly _quotes = signal<Quote[]>([]);
  private readonly _page = signal(1);
  private readonly _status = signal<ListStatus>('idle');
  private readonly _error = signal<string | null>(null);
  private readonly _searchTerm = signal('');
  private readonly _selected = signal<SelectedState>({ status: 'none' });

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
  readonly loading = computed(() => this._status() === 'loading' || this._status() === 'idle');
  // Empty only after a successful load: not while loading, not after an error.
  readonly empty = computed(() => this._status() === 'success' && this._quotes().length === 0);

  // Search is client-side over the loaded page: the API has no search parameter.
  readonly filteredQuotes = computed(() => {
    const term = this._searchTerm().trim().toLowerCase();
    const quotes = this._quotes();
    if (!term) {
      return quotes;
    }
    return quotes.filter(
      (q) => q.author.toLowerCase().includes(term) || q.text.toLowerCase().includes(term),
    );
  });

  // The API returns no total count, so a full page is the only hint that
  // another page may exist.
  readonly hasNextPage = computed(
    () => this._status() === 'success' && this._quotes().length === PAGE_SIZE,
  );
  readonly hasPreviousPage = computed(() => this._page() > 1);

  // The selected quote itself, or null while loading / on error.
  readonly selectedQuote = computed(() => {
    const selected = this._selected();
    return selected.status === 'success' ? selected.quote : null;
  });

  // ---- List ----

  // Show page N. Already being fetched: nothing is sent. Already on screen:
  // it stays, and one background request checks it.
  loadPage(page: number): void {
    if (page === this._page()) {
      if (this.listInFlight) {
        return;
      }
      if (this._status() === 'success') {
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
    this.fetchQuote(id, { background: selected.status === 'success' && selected.quote.id === id });
  }

  // Retry button on the detail page: ask again for the same id.
  retrySelected(): void {
    const selected = this._selected();
    if (selected.status === 'error' || selected.status === 'not-found') {
      this.fetchQuote(selected.id, { background: false });
    }
  }

  // The route parameter is not a quote id: cancel any pending request and
  // show why, without calling the API.
  selectInvalid(raw: string): void {
    this.cancelDetail();
    this._selected.set({ status: 'invalid', raw });
  }

  // ---- Requests ----

  // background: keep what is on screen while asking; only a successful
  // answer replaces it.
  private fetchPage(page: number, { background }: { background: boolean }): void {
    this.listRequest?.unsubscribe(); // aborts an older page request
    this._page.set(page);
    if (!background) {
      this._status.set('loading');
      this._error.set(null);
    }
    this.listInFlight = true;
    this.listRequest = this.quoteService.getQuotes(page, PAGE_SIZE).subscribe({
      next: (quotes) => {
        this.listInFlight = false;
        this._quotes.set(quotes);
        this._error.set(null);
        this._status.set('success');
      },
      error: (error: unknown) => {
        this.listInFlight = false;
        if (background) {
          return; // the check failed: keep the list on screen
        }
        this._quotes.set([]);
        this._error.set(messageFor(error));
        this._status.set('error');
      },
    });
  }

  // background: keep the quote on screen while asking. A 404 still replaces
  // it (the quote was deleted); any other failure keeps it.
  private fetchQuote(id: number, { background }: { background: boolean }): void {
    this.cancelDetail(); // aborts the request for the previous id
    if (!background) {
      this._selected.set({ status: 'loading', id });
    }
    this.detailInFlightId = id;
    this.detailRequest = this.quoteService.getQuoteById(id).subscribe({
      next: (quote) => {
        this.detailInFlightId = null;
        this._selected.set({ status: 'success', quote });
      },
      error: (error: unknown) => {
        this.detailInFlightId = null;
        // 404: unknown id or soft-deleted quote (QuotesApi returns no body).
        if (error instanceof ApiError && error.kind === 'not-found') {
          this._selected.set({ status: 'not-found', id });
        } else if (!background) {
          this._selected.set({ status: 'error', id, message: messageFor(error) });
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
