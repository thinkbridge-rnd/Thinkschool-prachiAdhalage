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
