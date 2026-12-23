import { DatePipe } from '@angular/common';
import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, computed, effect, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { Observable, Subject, catchError, map, of, startWith, switchMap } from 'rxjs';
import { SignIn } from './auth/sign-in';
import { CreateQuoteForm } from './create-quote/create-quote-form';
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
  imports: [DatePipe, SignIn, CreateQuoteForm],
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
  readonly detail = toSignal(
    this.selection$.pipe(switchMap((id) => this.loadDetail(id))),
    { initialValue: IDLE_DETAIL },
  );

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

  // A quote was created: reload the current page so the list reflects it.
  onQuoteCreated(): void {
    this.retry();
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
