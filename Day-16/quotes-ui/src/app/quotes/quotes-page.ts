import { ChangeDetectionStrategy, Component, computed, effect, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { map } from 'rxjs';
import { AuthService } from '../auth/auth.service';
import { SignIn } from '../auth/sign-in';
import { CreateQuoteForm } from '../create-quote/create-quote-form';
import { API_ERROR_MESSAGES, ApiError } from '../core/http/api-error';
import { Quote } from '../quote.model';
import { QuoteService } from '../quote.service';

export type LoadStatus = 'loading' | 'success' | 'error';

export const PAGE_SIZE = 10;

// /quotes?page=N. The page number is in the URL, so Back from a quote's
// detail page, a refresh or a shared link shows the same page. Anything
// that is not a positive integer means page 1.
export function parsePage(raw: string | null): number {
  if (raw === null || !/^[1-9]\d{0,5}$/.test(raw)) {
    return 1;
  }
  return Number(raw);
}

// The /quotes route: the list (Day 13-15), search, paging and the create
// form. Selecting a quote navigates to /quotes/:id (lazy-loaded).
@Component({
  selector: 'app-quotes-page',
  imports: [RouterLink, SignIn, CreateQuoteForm],
  templateUrl: './quotes-page.html',
  styleUrl: './quotes-page.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class QuotesPage {
  private readonly quoteService = inject(QuoteService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  readonly auth = inject(AuthService);

  readonly pageSize = PAGE_SIZE;

  // Read from the URL (Router API). queryParamMap emits synchronously.
  readonly page = toSignal(
    this.route.queryParamMap.pipe(map((params) => parsePage(params.get('page')))),
    { requireSync: true },
  );

  // Writable state.
  readonly quotes = signal<Quote[]>([]);
  readonly searchTerm = signal('');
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
        // Already an ApiError with a friendly message (errorInterceptor), and
        // only after the retry interceptor gave up (GET: up to 2 retries).
        error: (error: unknown) => {
          this.quotes.set([]);
          this.errorMessage.set(messageFor(error));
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
      this.goToPage(this.page() + 1);
    }
  }

  previousPage(): void {
    if (this.hasPreviousPage()) {
      this.goToPage(this.page() - 1);
    }
  }

  retry(): void {
    this.reload.update((n) => n + 1);
  }

  // A quote was created: reload the current page so the list reflects it.
  onQuoteCreated(): void {
    this.retry();
  }

  private goToPage(page: number): void {
    void this.router.navigate([], {
      relativeTo: this.route,
      queryParams: { page: page === 1 ? null : page },
    });
  }
}

// The friendly message from errorInterceptor. Never the raw response body.
function messageFor(error: unknown): string {
  return error instanceof ApiError ? error.message : API_ERROR_MESSAGES.unknown;
}
