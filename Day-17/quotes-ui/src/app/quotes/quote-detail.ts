import { DatePipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { parseQuoteId } from './quote-id';
import { QuotesStore } from './quotes.store';

// The /quotes/:id route. Lazy-loaded (loadComponent in app.routes.ts), so
// this component and its template are in their own chunk. The selected
// quote's state lives in QuotesStore; this component only turns the route
// parameter into store calls and shows store.selected().
@Component({
  selector: 'app-quote-detail',
  imports: [DatePipe, RouterLink],
  templateUrl: './quote-detail.html',
  styleUrl: './quote-detail.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class QuoteDetail {
  readonly store = inject(QuotesStore);

  constructor() {
    // paramMap, not a one-off snapshot: the Router reuses this component when
    // only :id changes (/quotes/3 -> /quotes/4). It emits synchronously, so
    // the store is already on the new id before the first render.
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
}
