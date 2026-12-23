import { HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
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
import {
  FieldTree,
  FormField,
  FormRoot,
  TreeValidationResult,
  form,
  submit,
} from '@angular/forms/signals';
import { firstValueFrom } from 'rxjs';
import { AuthService } from '../auth/auth.service';
import { CreateQuoteRequest, Quote } from '../quote.model';
import { QuoteService } from '../quote.service';
import {
  AUTHOR_MAX_LENGTH,
  QuoteField,
  TEXT_MAX_LENGTH,
  quoteSchema,
} from './quote-validators';

// Result of the last submit. "Submitting" is not stored here: Signal Forms
// tracks it itself (quoteForm().submitting()).
export type SubmitOutcome =
  | { status: 'idle' }
  | { status: 'success'; quote: Quote }
  // needsSignIn: the API answered 401, so the message tells the user to sign in.
  | { status: 'error'; message: string; canRetry: boolean; needsSignIn: boolean };

// DOM order of the fields: focus goes to the first invalid one in this order.
const FIELD_ORDER: readonly QuoteField[] = ['author', 'text'];

const EMPTY: CreateQuoteRequest = { author: '', text: '' };

@Component({
  selector: 'app-create-quote-form',
  imports: [FormRoot, FormField],
  templateUrl: './create-quote-form.html',
  styleUrl: './create-quote-form.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CreateQuoteForm {
  private readonly quoteService = inject(QuoteService);
  private readonly auth = inject(AuthService);
  private readonly injector = inject(Injector);

  readonly authorMaxLength = AUTHOR_MAX_LENGTH;
  readonly textMaxLength = TEXT_MAX_LENGTH;

  // Emits the quote the API created, so the parent can refresh its list.
  readonly created = output<Quote>();

  // The model IS the request body: exactly CreateQuoteRequest { author, text }.
  readonly model = signal<CreateQuoteRequest>({ ...EMPTY });

  // form() wraps the model signal (no copy of the data) and applies the schema.
  // <form [formRoot]> calls submit(), which: marks every field touched, runs
  // onInvalid if a rule fails, refuses a second submit while one is running,
  // and puts the errors returned by action() on the fields they name.
  readonly quoteForm = form(this.model, quoteSchema, {
    submission: {
      action: () => this.save(),
      onInvalid: () => {
        this.outcome.set({ status: 'idle' });
        this.focusFirstInvalid();
      },
    },
  });

  readonly outcome = signal<SubmitOutcome>({ status: 'idle' });
  readonly submitting = computed(() => this.quoteForm().submitting());

  private readonly submitButton =
    viewChild.required<ElementRef<HTMLButtonElement>>('submitButton');

  // Signal Forms has dirty() but no pristine() signal: pristine is derived.
  readonly pristine = computed(() => !this.quoteForm().dirty());

  constructor() {
    // After a 401 the alert says "You are not signed in". Once the user signs
    // in again that is no longer true, so remove it. Typed values stay.
    effect(() => {
      if (!this.auth.isSignedIn()) {
        return;
      }
      const outcome = untracked(this.outcome);
      if (outcome.status === 'error' && outcome.needsSignIn) {
        this.outcome.set({ status: 'idle' });
      }
    });

    // Dirty state in use: once the user edits the form after a save, the
    // "Quote saved" message is about the previous quote, so clear it.
    effect(() => {
      if (this.quoteForm().dirty() && untracked(this.outcome).status === 'success') {
        this.outcome.set({ status: 'idle' });
      }
    });
  }

  // The message to show for a field, or null. Shown only once the field is
  // touched: after blur, or after a submit attempt (submit() marks all touched).
  // errors() holds the schema rule's error and, after a 400, the API's message.
  errorMessage(field: QuoteField): string | null {
    const state = this.quoteForm[field]();
    if (!state.touched()) {
      return null;
    }
    return state.errors()[0]?.message ?? null;
  }

  // Ids for aria-describedby. The error id is listed only while the error
  // element is rendered (same errorMessage() condition as the template).
  describedBy(field: QuoteField): string {
    const hint = `quote-${field}-hint`;
    return this.errorMessage(field) === null ? hint : `quote-${field}-error ${hint}`;
  }

  // Length the API will check: the value after trimming.
  trimmedLength(field: QuoteField): number {
    return this.model()[field].trim().length;
  }

  // "Try again" button. submit() reuses the options given to form() above,
  // including its own duplicate-submit guard.
  //
  // The error alert, and this button inside it, is removed while saving. If
  // the focused button is removed, the browser drops focus to <body> and a
  // keyboard or screen-reader user is thrown out of the form. So move focus
  // first, to "Add quote": it stays in the DOM, shows "Saving…" while the
  // request runs, and the result is announced by role="status" / role="alert".
  retry(): void {
    this.submitButton().nativeElement.focus();
    void submit(this.quoteForm);
  }

  // "Sign in" button, shown instead of "Try again" after a 401: retrying
  // while signed out would only get another 401. Moves keyboard focus to the
  // sign-in form's Email field (another component, so via AuthService).
  goToSignIn(): void {
    this.auth.requestSignInFocus();
  }

  // submission.action: runs only when every rule passes. It must return a
  // Promise, so the Observable from QuoteService is converted. It never
  // throws: a rejected action would reject submit()'s promise, which
  // [formRoot] does not handle.
  private async save(): Promise<TreeValidationResult> {
    this.outcome.set({ status: 'idle' });
    // Exactly the CreateQuoteRequest body, values as typed: Quote.Create()
    // trims them on the server.
    const { author, text } = this.model();
    const request: CreateQuoteRequest = { author, text };
    try {
      const quote = await firstValueFrom(this.quoteService.createQuote(request));
      // reset(value) sets the value and clears touched and dirty.
      this.quoteForm().reset({ ...EMPTY });
      this.outcome.set({ status: 'success', quote });
      this.created.emit(quote);
      return undefined;
    } catch (error: unknown) {
      return this.handleError(error);
    }
  }

  private handleError(error: unknown): TreeValidationResult {
    if (!(error instanceof HttpErrorResponse)) {
      this.outcome.set({
        status: 'error',
        message: 'Something went wrong while saving the quote. Please try again.',
        canRetry: true,
        needsSignIn: false,
      });
      return undefined;
    }

    if (error.status === 400) {
      const fieldErrors = this.toFieldErrors(error.error);
      if (fieldErrors.length > 0) {
        this.outcome.set({
          status: 'error',
          message: 'The quote was not saved. Fix the highlighted fields and submit again.',
          canRetry: false,
          needsSignIn: false,
        });
        this.focusFirstInvalid();
        // submit() attaches these to the fields. Signal Forms removes a
        // field's server error by itself when that field's value changes.
        return fieldErrors;
      }
    }

    // No "Try again" for 403 (permanent for this account) or for 401
    // (retrying while signed out fails again; the alert offers "Sign in").
    this.outcome.set({
      status: 'error',
      message: describeSaveError(error),
      canRetry: error.status !== 403 && error.status !== 401,
      needsSignIn: error.status === 401,
    });

    // The API rejected the token (expired after 15 minutes, or invalid):
    // forget it so the sign-in form appears. The typed values stay. After
    // the user signs in, the sign-in form sends focus back to "Add quote".
    if (error.status === 401) {
      this.auth.clearSession();
      this.auth.setReturnFocusAfterSignIn(() => this.submitButton().nativeElement.focus());
    }
    return undefined;
  }

  // QuotesApi 400 = ValidationProblem: { errors: { author: [...], text: [...] } }.
  private toFieldErrors(
    body: unknown,
  ): { kind: 'server'; message: string; fieldTree: FieldTree<string> }[] {
    if (!isValidationProblem(body)) {
      return [];
    }
    const result: { kind: 'server'; message: string; fieldTree: FieldTree<string> }[] = [];
    for (const [key, messages] of Object.entries(body.errors)) {
      const field = FIELD_ORDER.find((f) => f === key.toLowerCase());
      const message = Array.isArray(messages) ? messages[0] : undefined;
      if (field && typeof message === 'string') {
        result.push({ kind: 'server', message, fieldTree: this.quoteForm[field] });
      }
    }
    return result;
  }

  // Moves keyboard focus to the first invalid field, after the next render,
  // so aria-invalid, aria-describedby and the error text are already in the
  // DOM when the screen reader announces the field. focusBoundControl() is the
  // Signal Forms way to focus the control bound with [formField].
  private focusFirstInvalid(): void {
    afterNextRender(
      {
        write: () => {
          const first = FIELD_ORDER.find((field) => this.quoteForm[field]().invalid());
          if (first) {
            this.quoteForm[first]().focusBoundControl();
          }
        },
      },
      { injector: this.injector },
    );
  }
}

function isValidationProblem(body: unknown): body is { errors: Record<string, unknown> } {
  if (typeof body !== 'object' || body === null || !('errors' in body)) {
    return false;
  }
  const errors: unknown = body.errors;
  return typeof errors === 'object' && errors !== null;
}

// User-facing text for a failed save. Never shows the response body.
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
