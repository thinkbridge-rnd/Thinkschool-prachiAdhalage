import { ChangeDetectionStrategy, Component, effect, inject, untracked } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { map } from 'rxjs';
import { AuthService } from '../auth/auth.service';
import { SignIn } from '../auth/sign-in';
import { CreateQuoteForm } from '../create-quote/create-quote-form';
import { PAGE_SIZE, QuotesStore } from './quotes.store';

export { PAGE_SIZE };

// /quotes?page=N. The page number is in the URL, so Back from a quote's
// detail page, a refresh or a shared link shows the same page. Anything
// that is not a positive integer means page 1.
export function parsePage(raw: string | null): number {
  if (raw === null || !/^[1-9]\d{0,5}$/.test(raw)) {
    return 1;
  }
  return Number(raw);
}

// The /quotes route: list, search, paging and the create form. All quote
// state lives in QuotesStore; this component reads it and forwards the
// user's actions. The page number comes from the URL.
@Component({
  selector: 'app-quotes-page',
  imports: [RouterLink, SignIn, CreateQuoteForm],
  templateUrl: './quotes-page.html',
  styleUrl: './quotes-page.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class QuotesPage {
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  readonly auth = inject(AuthService);
  readonly store = inject(QuotesStore);

  readonly pageSize = PAGE_SIZE;

  // The page asked for in the URL (Router API). queryParamMap emits synchronously.
  private readonly urlPage = toSignal(
    this.route.queryParamMap.pipe(map((params) => parsePage(params.get('page')))),
    { requireSync: true },
  );

  constructor() {
    // The URL decides the page; the store decides whether a request is needed.
    // untracked: loadPage() reads the store's own signals (page, status). Read
    // inside this effect they would become its dependencies, and the effect
    // would run again on every status change.
    effect(() => {
      const page = this.urlPage();
      untracked(() => this.store.loadPage(page));
    });

    // Side effect: log whenever the visible result changes.
    effect(() => {
      console.log(
        `[quotes] page ${this.store.page()}: showing ${this.store.filteredQuotes().length} of ` +
          `${this.store.quotes().length} (search: "${this.store.searchTerm()}")`,
      );
    });
  }

  nextPage(): void {
    if (this.store.hasNextPage()) {
      this.goToPage(this.store.page() + 1);
    }
  }

  previousPage(): void {
    if (this.store.hasPreviousPage()) {
      this.goToPage(this.store.page() - 1);
    }
  }

  retry(): void {
    this.store.reload();
  }

  // A quote was created: the list on screen is out of date.
  onQuoteCreated(): void {
    this.store.quoteCreated();
  }

  private goToPage(page: number): void {
    void this.router.navigate([], {
      relativeTo: this.route,
      queryParams: { page: page === 1 ? null : page },
    });
  }
}
