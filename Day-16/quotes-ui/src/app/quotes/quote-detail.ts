import { DatePipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Observable, Subject, catchError, map, of, startWith, switchMap } from 'rxjs';
import { API_ERROR_MESSAGES, ApiError } from '../core/http/api-error';
import { Quote } from '../quote.model';
import { QuoteService } from '../quote.service';
import { parseQuoteId } from './quote-id';

// What the detail page shows. 'invalid' never reaches the API.
export type DetailState =
  | { status: 'invalid'; raw: string }
  | { status: 'loading'; id: number }
  | { status: 'success'; quote: Quote }
  | { status: 'not-found'; id: number }
  | { status: 'error'; id: number; message: string };

// The /quotes/:id route. Lazy-loaded (loadComponent in app.routes.ts), so
// this file, DatePipe and this template are in their own chunk, fetched the
// first time a detail URL is opened. Nothing else may import it at runtime.
@Component({
  selector: 'app-quote-detail',
  imports: [DatePipe, RouterLink],
  templateUrl: './quote-detail.html',
  styleUrl: './quote-detail.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class QuoteDetail {
  private readonly quoteService = inject(QuoteService);
  private readonly route = inject(ActivatedRoute);

  // Retry button: asks for the same id again.
  private readonly retry$ = new Subject<void>();

  // The Router reuses this component when only :id changes (/quotes/3 ->
  // /quotes/4), so the id is read from paramMap, which emits every change,
  // not from a one-off snapshot. switchMap unsubscribes from the previous
  // request as soon as a new id (or Retry) arrives; HttpClient aborts it, so
  // a slower response for an old id can never replace the current quote.
  readonly state = toSignal(
    this.route.paramMap.pipe(
      map((params) => params.get('id') ?? ''),
      switchMap((raw): Observable<DetailState> => {
        const id = parseQuoteId(raw);
        if (id === null) {
          return of({ status: 'invalid', raw });
        }
        return this.retry$.pipe(
          startWith(undefined),
          switchMap(() => this.load(id)),
        );
      }),
    ),
    { requireSync: true },
  );

  retry(): void {
    this.retry$.next();
  }

  private load(id: number): Observable<DetailState> {
    return this.quoteService.getQuoteById(id).pipe(
      map((quote): DetailState => ({ status: 'success', quote })),
      catchError((error: unknown) => of(toDetailError(id, error))),
      startWith<DetailState>({ status: 'loading', id }),
    );
  }
}

function toDetailError(id: number, error: unknown): DetailState {
  // 404: unknown id or soft-deleted quote (QuotesApi returns no body).
  if (error instanceof ApiError && error.kind === 'not-found') {
    return { status: 'not-found', id };
  }
  // The friendly message from errorInterceptor, never the raw body.
  const message = error instanceof ApiError ? error.message : API_ERROR_MESSAGES.unknown;
  return { status: 'error', id, message };
}
