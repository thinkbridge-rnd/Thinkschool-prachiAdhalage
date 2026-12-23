# Day 14 — Signal Forms preview: submission

Backend (Week-1 API, unchanged): `Day-12/piece2/QuotesApi`
Reactive Forms version (Piece 1): `Day-14/piece1/quotes-ui`
Signal Forms version (Piece 2, this one): `Day-14/piece2/quotes-ui`
Angular **21.2.28**; Signal Forms = `@angular/forms/signals` (already part of `@angular/forms`, every API `@experimental`). No dependency added.

## The real API contract this form is built on

| | |
|---|---|
| Endpoint | `POST /api/quotes` — `QuoteExtensions.cs`, `.RequireAuthorization("can-edit-quotes")` (Bearer token with `quotes.write`) |
| Body | `CreateQuoteRequest(string? Author, string? Text)` (`CreateQuoteRequest.cs`) → exactly `{ "author", "text" }` |
| Rules | `QuoteRequestValidator`: `IsNullOrWhiteSpace` → "Author is required." / "Quote text is required."; then `Quote.Create()`: trims, author 1–200 (`Quote.MaxAuthorLength`), text 1–1000 (`Quote.MaxTextLength`) → "Author must be between 1 and 200 characters." / "Quote text must be between 1 and 1000 characters." |
| Responses | 201 created quote · 400 ValidationProblem `{ errors: { author: [...], text: [...] } }` · 401 / 403 empty body · 500 ProblemDetails |
| Set by the server | `id`, `ownerId` (from the token), `createdAt` (`IClock`), `isDeleted` |

---
```
I want to implement a second version of my existing Create Quote form using Angular Signal Forms (preview).

My existing implementation is in:

- Previous implementation: `Day-14/piece1`
- New implementation: `Day-14/piece2`
- Backend API: `Day-12/piece2/QuotesApi`

The goal is to rebuild the same Create Quote functionality using Angular Signal Forms and compare it with the Reactive Forms implementation from Piece 1.

IMPORTANT: Work only inside `Day-14/piece2`. Do not modify or overwrite Piece 1 or the backend.

## PHASE 1 — ANALYSE BEFORE IMPLEMENTING

Do not modify any files initially.

First inspect the following:

1. Analyse the complete `Day-14/piece1` implementation.
2. Inspect its Create Quote component, HTML template, CSS and custom validators.
3. Understand how the existing QuoteService sends requests to the backend.
4. Inspect the authentication service and HTTP interceptor.
5. Inspect the existing Angular version and package dependencies.
6. Check whether the installed Angular version supports Signal Forms preview.
7. Verify the actual Signal Forms API available for this Angular version, including imports, form creation, validation, field state and submission handling.

Do not assume that Signal Forms uses the same API as Reactive Forms.

Do not invent APIs, methods or imports. Use the actual preview API supported by the installed Angular version.

Before making changes, show me:

- Existing project structure.
- Angular version.
- Relevant dependencies.
- How Piece 1 currently implements the form.
- How Signal Forms will replace the Reactive Forms implementation.
- Proposed files to create or modify.
- Any compatibility issues or limitations.

Wait until this analysis is complete, then proceed with implementation.

## PHASE 2 — IMPLEMENT SIGNAL FORMS

Create the new implementation inside:

`Day-14/piece2`

Build the same Create Quote form using Angular Signal Forms preview.

### Actual backend contract

Method: POST

Endpoint: `/api/quotes`

Backend file: `QuoteExtensions.cs`

Authorization policy: `can-edit-quotes`

Request DTO: `CreateQuoteRequest.cs`

```csharp
public record CreateQuoteRequest(
    string? Author,
    string? Text
);
```

Actual validation constraints:

- Author is required.
- Author maximum length is 200 characters.
- Text is required.
- Text maximum length is 1000 characters.
- Both fields reject empty and whitespace-only values.
- Both values are trimmed by `Quote.Create()` before validation and storage.
- Maximum lengths are checked after trimming.

Use these exact fields and constraints. Do not introduce additional fields.

### Form requirements

1. Use Angular Signal Forms preview API, not traditional Reactive Forms.
2. Define the form model using the supported Signal Forms approach.
3. Implement required and maximum-length validation matching the actual backend.
4. Ensure whitespace-only values are rejected.
5. Display meaningful field-level validation errors.
6. Implement pristine, dirty and touched state handling using the actual Signal Forms API.
7. Show validation messages at appropriate times.
8. Submit the exact request body expected by POST `/api/quotes`.
9. Reuse the existing QuoteService and authentication infrastructure wherever appropriate.
10. Preserve the existing authorization flow.

### Accessibility requirements

Maintain the same accessibility standards as Piece 1:

- Properly associated HTML labels.
- Dynamic `aria-invalid`.
- Correct `aria-describedby` references.
- No broken or nonexistent error-message IDs.
- Keyboard-operable form controls.
- Visible focus indicators.
- Move focus to the first invalid field after an invalid submission.
- Accessible success, loading and error feedback.

### Submission states

Implement and verify:

1. Pristine state.
2. Dirty state.
3. Touched state.
4. Empty form submission.
5. Invalid values.
6. Maximum-length validation.
7. Valid submission.
8. Submitting/loading state.
9. Successful API response.
10. Failed API submission, including server and authorization errors.

Prevent duplicate submissions and preserve entered values when an API request fails.

## PHASE 3 — COMPARE WITH REACTIVE FORMS

Prepare a short technical comparison between Piece 1 and Piece 2.

Cover:

1. How forms are created in both approaches.
2. How validation rules are defined.
3. How form state is accessed.
4. How errors are displayed.
5. How submission is handled.
6. How accessibility and focus management are implemented.
7. Where Signal Forms makes the implementation simpler.
8. Where Signal Forms preview still feels rough, limited or different from Reactive Forms.

Do not claim Signal Forms is completely equivalent to Reactive Forms without verifying it.

Mention any preview limitations or missing functionality you actually encounter.


Specifically check:

- Did you introduce any field not present in CreateQuoteRequest?
- Do the validators actually fire using the installed Signal Forms preview API?
- Are the 200 and 1000 character limits correct?
- Is whitespace-only input rejected?
- Does the form send the correct `{ author, text }` request body?
- Are pristine, dirty and touched states handled correctly?
- Do ARIA references point to real elements?
- Does focus move to the first invalid field?
- Are API errors handled correctly?
- Have you incorrectly claimed parity with Reactive Forms?


Do not invent a bug or fabricate verification results.


At the end, show the output of:

```bash
git status --short
git diff --stat
git diff --name-status
```

Count the actual changed files. Do not estimate the number.

## IMPORTANT WORKING RULES

- Analyse first, implement second.
- Keep Piece 1 untouched.
- Do not modify the backend.
- Do not introduce unnecessary dependencies.





## 2. The agent's output (Signal Forms version)

Copied unchanged from `src/app/create-quote/`, including the fixes described in section 4. The
focus hand-off for 401 also touched `auth/auth.service.ts` and `auth/sign-in.ts`; see the repo for those.

### `src/app/create-quote/quote-validators.ts`

```ts
import {
  ValidationError,
  maxLengthError,
  requiredError,
  schema,
  validate,
} from '@angular/forms/signals';
import { CreateQuoteRequest } from '../quote.model';

// Mirrors QuotesApi (Day-12/piece2) Quote.MaxAuthorLength and Quote.MaxTextLength.
// Quote.Create() trims both values and requires 1..max characters after trimming.
export const AUTHOR_MAX_LENGTH = 200;
export const TEXT_MAX_LENGTH = 1000;

export type QuoteField = keyof CreateQuoteRequest; // 'author' | 'text', nothing else

// Same wording as QuotesApi: QuoteRequestValidator ("... is required.") and
// Quote.Create() ("... must be between 1 and {max} characters.").
export const QUOTE_MESSAGES: Record<QuoteField, { required: string; length: string }> = {
  author: {
    required: 'Author is required.',
    length: `Author must be between 1 and ${AUTHOR_MAX_LENGTH} characters.`,
  },
  text: {
    required: 'Quote text is required.',
    length: `Quote text must be between 1 and ${TEXT_MAX_LENGTH} characters.`,
  },
};

// One rule for both fields, matching the API's order: missing first, then length.
//
// Why not the built-in required() and maxLength() from @angular/forms/signals
// (checked in the installed 21.2.28 code, not assumed):
// - required() treats only '', false and null as empty, so "   " passes.
//   The API rejects it (string.IsNullOrWhiteSpace).
// - maxLength() counts the raw value, and [formField] copies it to the input
//   as a native maxlength attribute, which stops typing at 200 raw characters.
//   The API trims first, so " " + 200 characters + " " is valid there.
// The error objects still use the standard kinds ('required', 'maxLength').
export function checkTrimmed(
  value: string,
  max: number,
  messages: { required: string; length: string },
): ValidationError.WithoutFieldTree | undefined {
  const trimmed = value.trim();
  if (trimmed.length === 0) {
    return requiredError({ message: messages.required });
  }
  if (trimmed.length > max) {
    return maxLengthError(max, { message: messages.length });
  }
  return undefined;
}

// The Signal Forms schema: validation rules bound to the model's paths.
export const quoteSchema = schema<CreateQuoteRequest>((path) => {
  validate(path.author, ({ value }) =>
    checkTrimmed(value(), AUTHOR_MAX_LENGTH, QUOTE_MESSAGES.author),
  );
  validate(path.text, ({ value }) => checkTrimmed(value(), TEXT_MAX_LENGTH, QUOTE_MESSAGES.text));
});
```

### `src/app/create-quote/create-quote-form.ts`

```ts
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
```

### `src/app/create-quote/create-quote-form.html`

```html
<!-- [formRoot] sets novalidate, prevents the native submit and calls submit()
     on quoteForm. Enter in Author, Enter/Space on the button all go through it. -->
<form
  class="quote-form"
  [formRoot]="quoteForm"
  [attr.aria-busy]="submitting() ? 'true' : null"
  [attr.data-pristine]="pristine()"
  data-testid="create-form"
>
  <p class="form-note">Both fields are required.</p>

  <div class="field">
    <label for="quote-author">Author</label>
    <!-- [formField] binds value both ways and marks the field touched on blur
         and dirty on input. It does not set aria-invalid: that stays manual. -->
    <input
      id="quote-author"
      type="text"
      [formField]="quoteForm.author"
      autocomplete="off"
      aria-required="true"
      [attr.aria-invalid]="errorMessage('author') ? 'true' : 'false'"
      [attr.aria-describedby]="describedBy('author')"
    />
    <p id="quote-author-hint" class="hint">
      Up to {{ authorMaxLength }} characters, not counting spaces at the start or end.
      <span class="count">{{ trimmedLength('author') }} of {{ authorMaxLength }} used.</span>
    </p>
    @if (errorMessage('author'); as message) {
      <p id="quote-author-error" class="field-error" data-testid="author-error">{{ message }}</p>
    }
  </div>

  <div class="field">
    <label for="quote-text">Quote text</label>
    <textarea
      id="quote-text"
      rows="4"
      [formField]="quoteForm.text"
      aria-required="true"
      [attr.aria-invalid]="errorMessage('text') ? 'true' : 'false'"
      [attr.aria-describedby]="describedBy('text')"
    ></textarea>
    <p id="quote-text-hint" class="hint">
      Up to {{ textMaxLength }} characters, not counting spaces at the start or end.
      <span class="count">{{ trimmedLength('text') }} of {{ textMaxLength }} used.</span>
    </p>
    @if (errorMessage('text'); as message) {
      <p id="quote-text-error" class="field-error" data-testid="text-error">{{ message }}</p>
    }
  </div>

  <!-- Stays focusable while saving (aria-disabled, not disabled), so focus is
       not lost; submit() itself refuses a second submit while one is running. -->
  <button
    #submitButton
    type="submit"
    class="primary"
    [attr.aria-disabled]="submitting() ? 'true' : null"
    data-testid="create-submit"
  >
    {{ submitting() ? 'Saving…' : 'Add quote' }}
  </button>

  @let o = outcome();

  <!-- Always in the DOM, so screen readers announce changes to its content. -->
  <div class="form-status" role="status" data-testid="create-status">
    @if (submitting()) {
      <p>Saving your quote…</p>
    } @else if (o.status === 'success') {
      <p class="success" data-testid="create-success">
        Quote saved: “{{ o.quote.text }}” by {{ o.quote.author }} (id {{ o.quote.id }}).
      </p>
    }
  </div>

  @if (o.status === 'error' && !submitting()) {
    <div class="form-error" role="alert" data-testid="create-error">
      <p>{{ o.message }}</p>
      @if (o.needsSignIn) {
        <!-- 401: moves focus to the sign-in form's Email field. -->
        <button type="button" (click)="goToSignIn()" data-testid="create-sign-in">Sign in</button>
      } @else if (o.canRetry) {
        <!-- 500 / unreachable: focus moves to "Add quote" while it retries. -->
        <button type="button" (click)="retry()" data-testid="create-retry">Try again</button>
      }
    </div>
  }
</form>
```

---

## 3. Verification log

### What was run
| Check | Result |
|---|---|
| Unit tests (`npx ng test --watch=false`, Vitest) | **Run 2026-12-23: 89 of 89 passed** (6 files) |
| Production build (`npx ng build`) | **Run 2026-12-23: succeeded** |
| Keyboard, by hand, real browser + real API | **Done 2026-12-23**, checked manually |
| axe DevTools, by hand, real browser + real API | **Done 2026-12-23: zero issues** |

### States and edges exercised (unit tests, real `form()` from the installed preview API)
| State | Input | What was asserted |
|---|---|---|
| **Pristine** | Fresh form | `pristine()` true (derived: Signal Forms has **no `pristine()` signal**, only `dirty()`), nothing touched, no errors shown |
| **Dirty** | Type in Author | Author `dirty()` true, Text still not dirty, form no longer pristine; editing after a save clears the old "Quote saved" message |
| **Touched** | Blur Author / submit | Blur → Author `touched()`; submit → every field touched (done by `submit()`); errors appear only once touched |
| **Validators firing** | Schema on a real `form()` | Empty → "… is required."; `"   "`, tabs, newlines → required; 201 / 1001 trimmed chars → the API's length messages; 200 / 1000 with spaces around → valid; changing the model re-validates |
| **Error display** | Empty submit | Both messages, `aria-invalid="true"`, `aria-describedby` = error id + hint id and every id exists, focus → Author (→ Text when only Text is invalid) |
| **Body** | Valid submit | Exactly `{ author, text }`; the model signal is typed as `CreateQuoteRequest` |
| **Submitting** | Request pending | "Saving…", `aria-disabled`, `aria-busy`, role=status text; second click / Enter → still **1** request (guard built into `submit()`) |
| **Clean submit (201)** | Valid values | "Quote saved … (id N)", form reset to pristine + untouched, `created` emitted, list reloads |
| **Failed submit: 400** | ValidationProblem on `text` | API message on the field, focus moves there, error clears itself when the field is edited |
| **Failed submit: 401** | Signed out / expired | Alert + **Sign in** button (no "Try again") → focus to Email; after sign-in, alert removed, focus back on **Add quote**, typed values kept |
| **Failed submit: 403** | Mocked | Permission message, no retry |
| **Failed submit: 500 / unreachable** | Mocked, body with `SqlException` | Generic message, body never shown; **Try again** keeps focus on **Add quote** |

403 and 500 are mocked in tests: every login token gets `quotes.write` (`JwtTokenService.cs:51`), and the API has no way to fail on purpose.

### Accessibility
- **Keyboard (manual, real browser):** checked by hand.
- **axe DevTools (manual, real browser):** **zero issues**.
- **Automated (unit tests):** labels, `aria-invalid`, `aria-describedby` resolving to real ids, focus to the first invalid field, focus kept in the form on "Try again", the 401 Email → Add quote focus path.
- **Not checked:** a screen reader (NVDA). `aria-busy` on the `<form>` wraps the `role="status"` region, so some screen readers may hold back "Saving your quote…" (kept for parity with Piece 1).

---

## 4. Bugs and wrong assumptions caught, and fixed

**A. Caught by me in review: the agent sent focus to "Add quote" for every error, including 401.**
The first fix for "Try again" losing focus moved focus to **Add quote** for every error. But after a
**401** the session is cleared, so retrying while signed out only gets another 401; the user's next
step is to sign in. I called it out and had it fixed:
- **401** → the alert shows **Sign in** instead of "Try again", moving focus to the sign-in form's **Email**;
  after a successful sign-in focus returns to **Add quote**, with the typed author and text kept.
- **500 / unreachable / unexpected** → **Try again** stays, with focus on **Add quote**.

The two forms are separate components, so they coordinate through `AuthService`
(`requestSignInFocus()`, `setReturnFocusAfterSignIn()`). Tests: the whole flow in `app.spec.ts`, plus
`create-quote-form.spec.ts` (401 shows "Sign in", sends nothing).

**B. Found in review: "Try again" dropped keyboard focus to `<body>`.** The alert, with the focused
button inside, is removed while saving. A temporary test showed focus on `BODY`; the regression test
failed first, then passed after the fix. (Piece 1 has the same bug and was left unchanged on purpose.)

**C. Preview-API traps checked in the installed code, not guessed:**
- the built-in **`required()` accepts `"   "`** (it only treats `''`, `false`, `null` as empty);
- the built-in **`maxLength()` counts untrimmed length**, and `[formField]` adds a native `maxlength`
  attribute, which stops typing at 200 raw characters.

Neither matches `Quote.Create()`, so one custom `validate()` rule (`checkTrimmed`) is used. Tests prove it
fires on a real `form()`, and that no `maxlength` / `required` attribute lands on the inputs.

**Found, not fixed (also in Piece 1):** text typed while a save is running is erased by the reset on
success; JavaScript `trim()` and .NET `IsNullOrWhiteSpace` disagree on U+0085 and U+FEFF.

---

## 5. What breaks if the Week-1 contract changes

`CreateQuoteRequest` and the 200 / 1000 limits are hand-copied into `quote.model.ts` and
`quote-validators.ts`; nothing generates or checks them against the API. Unit tests use mocked
responses, so they keep passing.

| Change in `CreateQuoteRequest` / `Quote.Create()` | What happens in this form |
|---|---|
| **Field renamed** (`Author` → `AuthorName`) | The form still sends `author` → 400 keyed `authorName` → no field matches → generic "request was invalid" alert, nothing highlighted. The list shows quotes without author names. |
| **New required field** (`Source`) | No input for it → every submit gets a 400 → **no quote can be saved**. |
| **Tighter length** (200 → 100) | 101–200 chars pass the client; the API's 400 lands on Author (key `author` matches), so the user can recover, but the hint still says "Up to 200". |
| **Looser length** (200 → 500) | The form blocks values the API would accept. |

Signal Forms difference: the model is typed as `CreateQuoteRequest`, so **if** `quote.model.ts` is
updated, `[formField]="quoteForm.author"` stops compiling and points at the template to fix. Reactive
Forms' `formControlName="author"` is only a string and would not. The real fix: generate the types and
limits from the API's OpenAPI document, or add a contract test against the running API.

---

## 6. Signal Forms vs Reactive Forms (short; full version in `COMPARISON.md`)

| | Reactive Forms (Piece 1) | Signal Forms (Piece 2) |
|---|---|---|
| Create | `FormGroup` / `FormControl`, the form owns the value | `form(signal<CreateQuoteRequest>(…), schema)`; the signal **is** the value |
| Rules | `ValidatorFn`s returning `{ key: true }` | `schema()` + `validate()` returning `{ kind, message }` |
| State | properties: `touched`, `dirty`, `pristine` | signals: `touched()`, `dirty()`; **no `pristine()`** |
| Errors | `hasError(...)` + message map; `setErrors({server})` | `errors()[0].message`; API errors returned from `action` attach to fields and clear on edit |
| Submit | own guard + `markAllAsTouched()` + Observable | `submit()`: marks touched, `onInvalid`, built-in double-submit guard, `submitting()` |
| Focus | `viewChild` refs | `focusBoundControl()` |
| ARIA | manual | manual (Signal Forms adds none) |

**Simpler:** typed signal model; `submit()` does the bookkeeping; server errors map to fields and clear
themselves; no template refs for focus; re-validation with no `updateValueAndValidity()`.

**Still rough:** every API is `@experimental`; built-in `required()` / `maxLength()` don't fit trimmed
rules; no `pristine()`; no ARIA help; submission is Promise-based (no cancel-on-destroy, `action` must
never throw, tests needed extra waiting); the app now runs both form systems (sign-in stayed on Reactive Forms).

**Not claimed:** general parity with Reactive Forms. Only this form was compared.
