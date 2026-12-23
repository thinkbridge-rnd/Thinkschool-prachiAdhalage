import { HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  Injector,
  afterNextRender,
  computed,
  effect,
  inject,
  output,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormControl, FormGroup, ReactiveFormsModule } from '@angular/forms';
import { AuthService } from '../auth/auth.service';
import { CreateQuoteRequest, Quote } from '../quote.model';
import { QuoteService } from '../quote.service';
import {
  AUTHOR_MAX_LENGTH,
  TEXT_MAX_LENGTH,
  maxTrimmedLength,
  requiredTrimmed,
} from './quote-validators';

export type QuoteField = 'author' | 'text';

export type SubmitState =
  | { status: 'idle' }
  | { status: 'submitting' }
  | { status: 'success'; quote: Quote }
  // needsSignIn: the API answered 401, so the message tells the user to sign in.
  | { status: 'error'; message: string; canRetry: boolean; needsSignIn: boolean };

// DOM order of the fields: focus goes to the first invalid one in this order.
const FIELD_ORDER: readonly QuoteField[] = ['author', 'text'];

// Same wording as QuotesApi (QuoteRequestValidator and Quote.Create()), so the
// client-side message matches the one the API would return for that value.
const MESSAGES: Record<QuoteField, { required: string; length: string }> = {
  author: {
    required: 'Author is required.',
    length: `Author must be between 1 and ${AUTHOR_MAX_LENGTH} characters.`,
  },
  text: {
    required: 'Quote text is required.',
    length: `Quote text must be between 1 and ${TEXT_MAX_LENGTH} characters.`,
  },
};

@Component({
  selector: 'app-create-quote-form',
  imports: [ReactiveFormsModule],
  templateUrl: './create-quote-form.html',
  styleUrl: './create-quote-form.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CreateQuoteForm {
  private readonly quoteService = inject(QuoteService);
  private readonly auth = inject(AuthService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly injector = inject(Injector);

  readonly authorMaxLength = AUTHOR_MAX_LENGTH;
  readonly textMaxLength = TEXT_MAX_LENGTH;

  // Emits the quote the API created, so the parent can refresh its list.
  readonly created = output<Quote>();

  readonly form = new FormGroup({
    author: new FormControl('', {
      nonNullable: true,
      validators: [requiredTrimmed, maxTrimmedLength(AUTHOR_MAX_LENGTH)],
    }),
    text: new FormControl('', {
      nonNullable: true,
      validators: [requiredTrimmed, maxTrimmedLength(TEXT_MAX_LENGTH)],
    }),
  });

  readonly state = signal<SubmitState>({ status: 'idle' });
  readonly submitting = computed(() => this.state().status === 'submitting');

  private readonly authorInput = viewChild.required<ElementRef<HTMLInputElement>>('authorInput');
  private readonly textInput = viewChild.required<ElementRef<HTMLTextAreaElement>>('textInput');

  constructor() {
    // After a 401 the alert says "You are not signed in". Once the user signs
    // in again that is no longer true, so remove it instead of leaving a false
    // alert next to "Signed in as …". The typed values stay in the form.
    // Other errors (403, 500, 400) are not about signing in and stay.
    effect(() => {
      if (!this.auth.isSignedIn()) {
        return;
      }
      const state = untracked(this.state);
      if (state.status === 'error' && state.needsSignIn) {
        this.state.set({ status: 'idle' });
      }
    });
  }

  // The message to show for a field, or null. An error is shown only once the
  // field is touched: after the user leaves it, or after a submit attempt
  // (markAllAsTouched). Client rules first, then a message from the API.
  errorMessage(field: QuoteField): string | null {
    const control = this.form.controls[field];
    if (!control.invalid || !control.touched) {
      return null;
    }
    if (control.hasError('requiredTrimmed')) {
      return MESSAGES[field].required;
    }
    if (control.hasError('maxTrimmedLength')) {
      return MESSAGES[field].length;
    }
    const server: unknown = control.getError('server');
    return typeof server === 'string' ? server : null;
  }

  // Ids for aria-describedby. The error id is listed only while the error
  // element is rendered (same errorMessage() condition as the template), so
  // the attribute never points at an element that does not exist.
  describedBy(field: QuoteField): string {
    const hint = `quote-${field}-hint`;
    return this.errorMessage(field) === null ? hint : `quote-${field}-error ${hint}`;
  }

  // Length the API will check: the value after trimming.
  trimmedLength(field: QuoteField): number {
    return this.form.controls[field].value.trim().length;
  }

  submit(): void {
    // Duplicate-submit guard: Enter in a field, or the button pressed again,
    // while a request is in flight does nothing.
    if (this.submitting()) {
      return;
    }

    if (this.form.invalid) {
      this.form.markAllAsTouched();
      this.state.set({ status: 'idle' });
      this.focusFirstInvalid();
      return;
    }

    // Exactly the CreateQuoteRequest body. The values are sent as typed:
    // Quote.Create() trims them on the server.
    const request: CreateQuoteRequest = {
      author: this.form.controls.author.value,
      text: this.form.controls.text.value,
    };

    this.state.set({ status: 'submitting' });
    this.quoteService
      .createQuote(request)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (quote) => {
          this.form.reset();
          this.state.set({ status: 'success', quote });
          this.created.emit(quote);
        },
        error: (error: unknown) => this.handleError(error),
      });
  }

  private handleError(error: unknown): void {
    if (!(error instanceof HttpErrorResponse)) {
      this.state.set({
        status: 'error',
        message: 'Something went wrong while saving the quote. Please try again.',
        canRetry: true,
        needsSignIn: false,
      });
      return;
    }

    if (error.status === 400 && this.applyServerFieldErrors(error.error)) {
      this.state.set({
        status: 'error',
        message: 'The quote was not saved. Fix the highlighted fields and submit again.',
        canRetry: false,
        needsSignIn: false,
      });
      this.focusFirstInvalid();
      return;
    }

    // 403 is permanent for this account, so no "Try again" button for it.
    this.state.set({
      status: 'error',
      message: describeSaveError(error),
      canRetry: error.status !== 403,
      needsSignIn: error.status === 401,
    });

    // The API rejected the token (expired after 15 minutes, or invalid):
    // forget it so the sign-in form appears. The typed values stay in the form.
    if (error.status === 401) {
      this.auth.clearSession();
    }
  }

  // QuotesApi 400 = ValidationProblem: { errors: { author: [...], text: [...] } }.
  // Puts each message on its control. Returns false if no field was matched.
  private applyServerFieldErrors(body: unknown): boolean {
    if (!isValidationProblem(body)) {
      return false;
    }
    let applied = false;
    for (const [key, messages] of Object.entries(body.errors)) {
      const field = FIELD_ORDER.find((f) => f === key.toLowerCase());
      const message = Array.isArray(messages) ? messages[0] : undefined;
      if (field && typeof message === 'string') {
        const control = this.form.controls[field];
        control.setErrors({ server: message });
        control.markAsTouched();
        applied = true;
      }
    }
    return applied;
  }

  // Moves keyboard focus to the first invalid field. It runs after the next
  // render, so aria-invalid and aria-describedby (and the error text) are
  // already in the DOM when the screen reader announces the focused field.
  private focusFirstInvalid(): void {
    const first = FIELD_ORDER.find((field) => this.form.controls[field].invalid);
    if (!first) {
      return;
    }
    const element = first === 'author' ? this.authorInput() : this.textInput();
    afterNextRender({ write: () => element.nativeElement.focus() }, { injector: this.injector });
  }
}

function isValidationProblem(body: unknown): body is { errors: Record<string, unknown> } {
  if (typeof body !== 'object' || body === null || !('errors' in body)) {
    return false;
  }
  const errors: unknown = body.errors;
  return typeof errors === 'object' && errors !== null;
}

// User-facing text for a failed save. Never shows the response body:
// QuotesApi's 500 ProblemDetails is generic, but other layers might not be.
function describeSaveError(error: HttpErrorResponse): string {
  // status 0: no response. 5xx without a body: the dev-server proxy's
  // answer when QuotesApi is not running (QuotesApi itself sends ProblemDetails).
  if (error.status === 0 || (error.status >= 500 && !error.error)) {
    return 'Cannot reach the Quotes API. Check that it is running, then try again.';
  }
  switch (error.status) {
    case 401:
      return 'You are not signed in, or your session has expired. Sign in, then submit the quote again.';
    case 403:
      return 'Your account does not have permission to add quotes.';
    case 400:
      return 'The quote was not saved because the request was invalid. Check the fields and try again.';
    default:
      return 'Something went wrong while saving the quote. Please try again.';
  }
}
