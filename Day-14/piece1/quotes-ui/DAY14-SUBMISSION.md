# Day 14 — Reactive forms + accessibility: submission

Backend: QuotesApi, `Day-12/piece2/QuotesApi`. Frontend: `Day-14/piece1/quotes-ui` (Angular 21, zoneless, Reactive Forms).

---

## 1. The brief

> **Note:** this brief was rebuilt from the real API contract after the work was done. If your original prompt was different, paste that one here instead.

```text

# Day 14 — Reactive Forms + Accessibility

You are working on my existing Angular frontend project, which connects to ASP.NET Core Quotes API in day-12 piece2.

Your task is to implement a fully accessible **Create a Quote form using Angular Reactive Forms**.

Do not create a separate demo project. Work within the existing application structure and follow its current coding conventions.

## 1. Inspect the existing backend contract first

My actual Week-1 API endpoint is:

- Method: `POST`
- Endpoint: `/api/quotes`
- Defined in: `QuoteExtensions.cs` (around line 162)
- Authorization policy: `can-edit-quotes`

The request DTO is:

`CreateQuoteRequest.cs`

```csharp
public record CreateQuoteRequest(
    string? Author,
    string? Text
);
```

Before implementing the frontend:

1. Inspect the complete POST endpoint implementation.
2. Trace the request flow into the domain model and repository.
3. Inspect `Quote.Create()` and all related validation logic.
4. Identify the exact constraints for Author and Text:
   - Required or optional.
   - Minimum and maximum lengths, if applicable.
   - Empty and whitespace-only input handling.
   - Any trimming or normalization rules.
5. Inspect how the API returns validation errors and other HTTP errors.
6. Inspect the existing Angular project, HTTP services, authentication implementation and API configuration.

Use the actual backend contract as the source of truth.

Do not invent fields, validation constraints or endpoint behaviour.

## 2. Implement the Angular Reactive Form

Build a Create Quote form with exactly the fields required by the backend contract.

Requirements:

- Use Angular Reactive Forms (`FormGroup`, `FormControl` and/or `FormBuilder`).
- Implement validators matching the actual backend constraints.
- Display clear field-level validation messages.
- Show errors at appropriate times, including after an invalid submission.
- Prevent submission when the form is invalid.
- Submit the exact request body expected by `POST /api/quotes`.
- Integrate with the existing HTTP service or create an appropriately structured service if needed.
- Preserve the existing authentication mechanism and authorization flow.

Do not introduce unnecessary dependencies or change unrelated application functionality.

## 3. Full accessibility requirements

Accessibility is a core requirement, not an optional enhancement.

### Associated labels
- Every input must have a properly associated HTML label.
- Use matching `for` and `id` attributes.

### ARIA attributes
- Apply `aria-invalid` dynamically when a field is invalid.
- Use `aria-describedby` to connect each input to its corresponding validation message.
- Ensure the referenced error element actually exists when the attribute points to it.
- Do not leave broken or empty ARIA references.
- Ensure error messages are understandable to screen-reader users.

### Keyboard accessibility
- The entire form must be operable without a mouse.
- Support normal Tab and Shift+Tab navigation.
- Ensure the submit button can be activated using Enter and Space.
- Provide visible keyboard focus indicators.

### Focus management
When the user submits an invalid form:

1. Mark all form controls as touched.
2. Display validation errors.
3. Automatically move keyboard focus to the first invalid input.
4. Ensure the focus movement works in the actual browser DOM.

Do not merely highlight the first invalid field visually.

## 4. Form submission and error handling

Implement the following states:

**Empty state**
- Display appropriate required-field errors after submission.

**Invalid state**
- Display the exact validation message corresponding to the violated constraint.

**Submitting state**
- Display a loading indicator or suitable progress message.
- Prevent duplicate submissions.
- Prevent unintended repeated requests.

**Success state**
- Display meaningful success feedback after a successful API response.

**Server-error state**
- Handle HTTP errors gracefully.
- Display a useful error message to the user.
- Handle authorization failures such as 401 and 403 appropriately.
- Allow the user to retry when appropriate.
- Do not expose raw exception details to the user.

## 5. Accessibility testing

After implementing the form, verify its accessibility.

Check:

- Keyboard navigation.
- Associated labels.
- Correct `aria-invalid` values.
- Correct `aria-describedby` associations.
- Error announcement and focus management.
- Visible focus indicators.

Use axe if available in the existing project, or provide instructions for testing with NVDA or another screen reader.

Do not claim accessibility has been verified unless the tests were actually performed.

## 6. Code quality and architecture

- Follow the existing Angular version and project conventions.
- Use clean, maintainable TypeScript.
- Avoid unnecessary complexity.
- Keep validation logic understandable.
- Use appropriate Angular lifecycle and dependency injection patterns.
- Avoid hardcoded API URLs if the project already uses environment configuration.
- Do not introduce unrelated refactoring.
- Do not modify the backend 

## 7. Review your own implementation

After implementation:

1. Show me every file created or modified.
2. Explain the purpose of each file.
3. Explain each validator and how it matches the backend.
4. Explain how `aria-invalid` and `aria-describedby` work.
5. Explain how focus moves to the first invalid field.
6. Explain how the submitting and server-error states work.
7. Identify any assumptions you made.

Run the available build and tests.



## Final deliverables

Provide:

1. Complete Angular component TypeScript.
2. Complete Angular component HTML template.
3. Any necessary service or styling changes.
4. List of modified files.
5. Explanation of implementation decisions.



Work in stages: inspect the existing project and backend contract, implement the form, then review and test it.


```

---

## 2. The agent's output

These are the form component and its template, copied unchanged from `src/app/create-quote/`, including the bug fix from section 3. The validators file is also included because the component uses it.

### `src/app/create-quote/create-quote-form.ts`

```ts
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
```

### `src/app/create-quote/create-quote-form.html`

```html
<form
  class="quote-form"
  [formGroup]="form"
  (ngSubmit)="submit()"
  [attr.aria-busy]="submitting() ? 'true' : null"
  data-testid="create-form"
>
  <p class="form-note">Both fields are required.</p>

  <div class="field">
    <label for="quote-author">Author</label>
    <input
      #authorInput
      id="quote-author"
      type="text"
      formControlName="author"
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
      #textInput
      id="quote-text"
      rows="4"
      formControlName="text"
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
       not lost; submit() ignores presses until the request finishes. -->
  <button
    type="submit"
    class="primary"
    [attr.aria-disabled]="submitting() ? 'true' : null"
    data-testid="create-submit"
  >
    {{ submitting() ? 'Saving…' : 'Add quote' }}
  </button>

  @let s = state();

  <!-- Always in the DOM, so screen readers announce changes to its content. -->
  <div class="form-status" role="status" data-testid="create-status">
    @if (s.status === 'submitting') {
      <p>Saving your quote…</p>
    } @else if (s.status === 'success') {
      <p class="success" data-testid="create-success">
        Quote saved: “{{ s.quote.text }}” by {{ s.quote.author }} (id {{ s.quote.id }}).
      </p>
    }
  </div>

  @if (s.status === 'error') {
    <div class="form-error" role="alert" data-testid="create-error">
      <p>{{ s.message }}</p>
      @if (s.canRetry) {
        <button type="button" (click)="submit()" data-testid="create-retry">Try again</button>
      }
    </div>
  }
</form>
```

### `src/app/create-quote/quote-validators.ts`

```ts
import { AbstractControl, ValidationErrors, ValidatorFn } from '@angular/forms';

// Mirrors QuotesApi (Day-12/piece2) Quote.MaxAuthorLength and Quote.MaxTextLength.
// Quote.Create() trims both values and requires 1..max characters after trimming.
export const AUTHOR_MAX_LENGTH = 200;
export const TEXT_MAX_LENGTH = 1000;

// QuoteRequestValidator: string.IsNullOrWhiteSpace(value) -> "... is required."
// Empty and whitespace-only values both fail, unlike Validators.required,
// which accepts "   ".
export function requiredTrimmed(control: AbstractControl): ValidationErrors | null {
  const value: unknown = control.value;
  return typeof value === 'string' && value.trim().length > 0 ? null : { requiredTrimmed: true };
}

// Quote.Create(): trimmed.Length > max -> "... must be between 1 and {max} characters."
// The length is measured after trimming, so surrounding spaces do not count.
// Not Validators.maxLength (or the maxlength attribute), which count the raw value.
export function maxTrimmedLength(max: number): ValidatorFn {
  return (control: AbstractControl): ValidationErrors | null => {
    const value: unknown = control.value;
    if (typeof value !== 'string') {
      return null;
    }
    const actual = value.trim().length;
    return actual > max ? { maxTrimmedLength: { max, actual } } : null;
  };
}
```

---

## 3. Verification log

### What was run, and when
| Check | Status |
|---|---|
| Unit tests (`npx ng test --watch=false`, Vitest) | **Run 2026-12-23: 78 of 78 passed** (6 files), after the fix below |
| Production build (`npx ng build`) | **Run 2026-12-23: succeeded** |
| **axe DevTools extension (axe-core 4.14.1, WCAG 2.1 AA), manual, real API on http://localhost:4300** | **Run 2026-12-23: 0 issues in all 3 states** — empty form, after empty submit (errors shown), after a successful save (0 critical / serious / moderate / minor; 0 automatic, guided and manual issues) |
| **Keyboard check, manual, real API on http://localhost:4300** | **Done 2026-12-23: Tab moves through the fields and buttons, Enter submits** (no mouse used) |
| Real-browser script `a11y-check/check.mjs` (Chrome + puppeteer + axe-core, real API) | Written, **not run** (optional; covered above by the manual axe and keyboard checks) |
| NVDA screen reader, manual | **Not done** (the assignment accepts axe instead; steps are in `DAY14-REACTIVE-FORMS-A11Y.md`) |

### States and edge cases
| State | Input | What the test asserts | Where |
|---|---|---|---|
| Empty | Submit blank form: button click (spec), real Enter key on the button (check.mjs), Enter in a field simulated by a form `submit` event (spec) | "Author is required." + "Quote text is required.", focus → Author, **0 POSTs** | spec + check.mjs |
| Invalid: one field | Author filled, text empty; submitted by click (spec) and real Space key on the button (check.mjs) | Focus → Quote text; Author goes back to `aria-invalid="false"` | spec + check.mjs |
| Invalid: whitespace | Author `"    "` | "Author is required." (matches `IsNullOrWhiteSpace`), not the length message | spec + check.mjs |
| Invalid: too long | Author 201 / text 1001 trimmed chars | Exact API text: "Author must be between 1 and 200 characters." | spec + check.mjs |
| Edge: exact limit | 200 / 1000 chars with spaces around them | Accepted (length counted after trimming, like `Quote.Create`) | spec + validators spec |
| Body shape | Valid submit | POST body is exactly `{ author, text }`, no invented fields | spec |
| Submitting | spec: request held pending; check.mjs: real POST delayed 1.5 s | "Saving…", `aria-disabled` (button not `disabled`), `aria-busy`, role=status text. Spec: second click + submit event → still 1 request. check.mjs: focus stays on button; real Enter + Space → still **1 POST** | spec + check.mjs |
| 201 | Real API | "Quote saved: … (id N)", form cleared, `created` emitted, list reloads | spec + check.mjs (real) |
| 400 | ValidationProblem `{ errors: { text: [...] } }` | API message shown on that field, focus moves to it, cleared once the user edits | spec |
| 401 | Real API, signed out | role=alert "not signed in…", session cleared, typed values kept, Try again | spec + check.mjs (real) |
| 401 → sign in | Sign in after the 401 | Stale alert removed, values kept (**the bug below**) | spec (new) |
| 403 | Faked: the real login always grants `quotes.write` (`JwtTokenService.cs:51`) | Permission message, **no** Try again | spec + check.mjs (faked) |
| 500 | Faked, body contains `SqlException: secret` | Generic message, body details never shown, Try again | spec + check.mjs (faked) |
| Unreachable | status 0 (network error) | "Cannot reach the Quotes API…", Try again. (The dev proxy's empty 500 when the API is down is tested only for the **list** in `app.spec.ts`, not for this form; it is in the manual checklist.) | spec |

### How accessibility was checked
- **Keyboard, by hand (done):** Tab moves through the form's fields and buttons, and Enter submits it, without a mouse.
- **Keyboard path in check.mjs (written, not run):** Tab order Email → Password → Sign in → Author → Quote text → Add quote; Shift+Tab goes back; `:focus-visible` gives a solid 3px outline on inputs and the button; Enter and Space submit; sign-in works by keyboard and moves focus to "Signed in as…".
- **ARIA wiring:** each input has exactly one `<label for>`; after an empty submit `aria-invalid="true"` and `aria-describedby="quote-author-error quote-author-hint"`, and every id it lists exists in the DOM (checked in spec and in check.mjs).
- **What a screen reader gets (automated):** check.mjs reads Chrome's accessibility tree (CDP `Accessibility.getFullAXTree`): the Author textbox has name "Author", invalid = true, and its description starts with "Author is required.".
- **axe DevTools extension — run by hand, results recorded:** axe-core 4.14.1, WCAG 2.1 AA, against the real API. **0 issues** in each of: (1) empty form on load, (2) after pressing Add quote with both fields empty (errors, `aria-invalid`, `aria-describedby` present), (3) signed in, after a successful save ("Quote saved…" status). Automated scans cannot judge everything (whether messages make sense, focus order, what a screen reader says), so the keyboard path is checked separately.
- **axe-core in check.mjs** (not run yet; wcag2a/aa, wcag21a/aa, wcag22aa, best-practice), run 4 times: first load, empty-submit errors, 401 alert, success. Each expects 0 violations.
- **NVDA (manual):** not done; the checklist is in `DAY14-REACTIVE-FORMS-A11Y.md`.

### The bug I caught and had fixed: a false "not signed in" alert
- **Path:** `POST /api/quotes` → **401** → the form shows role=alert *"You are not signed in, or your session has expired. Sign in, then submit the quote again."* → the user signs in (`POST /api/auth/login`, page shows "Signed in as test@example.com") → **the alert stays.** The page says "not signed in" next to "Signed in as…", and a screen-reader user keeps meeting an alert that is no longer true.
- **Cause:** `handleError()` set the error state and cleared the session, but nothing ever reset that state when the user signed in again. The original 401 test only pressed Try again and never signed in again, so it passed.
- **How it was proven:** a new test (401 → sign in → expect no `create-error`, values kept) **failed** first: `AssertionError: expected <div …> to be null` (77 passed, 1 failed).
- **Fix (`create-quote-form.ts`):** the error state carries `needsSignIn` (true only for 401). An `effect()` on `auth.isSignedIn()` sets the form back to `idle` when a sign-in-related error is showing. Other errors (400/403/500) stay; a second new test checks a 500 alert survives sign-in. **After: 78 of 78 passed.**
- **Other wrong assumptions the code guards against** (each has a comment and a test): `Validators.required` accepts `"   "` but the API rejects it; `Validators.maxLength` counts untrimmed text but `Quote.Create` trims first; `aria-describedby` must not list an error id while the error isn't rendered.
- **Open, not fixed:** `aria-busy="true"` on the `<form>` wraps the `role="status"` region, so some screen readers may stay silent on "Saving your quote…". Check with NVDA; if silent, remove `aria-busy` from the form.

### What breaks if the quote contract changes
`Quote` / `CreateQuoteRequest` (`quote.model.ts`) and the limits (`AUTHOR_MAX_LENGTH = 200`, `TEXT_MAX_LENGTH = 1000` in `quote-validators.ts`) are hand-copied from the API. Nothing generates or checks them, so **every change below still compiles and the unit tests still pass** (they use mocked responses in today's shape).

| Change in the API | What happens in this form |
|---|---|
| **Field renamed** (`Author` → `AuthorName`) | The POST still sends `author`, so the API reports `authorName` missing → 400 `{ errors: { authorName: [...] } }`. `applyServerFieldErrors` only matches `author`/`text`, so **no field is highlighted**: the user gets "request was invalid. Check the fields" with nothing to fix, and Try again repeats the 400. In the list, `q.author` is `undefined`, so search throws in `app.ts:55` (`q.author.toLowerCase()`). |
| **New required field** (`Source`) | The form has no input for it. Client validation passes, the API returns 400 `{ errors: { source: [...] } }`, nothing matches → the same generic error; **no quote can ever be saved**. |
| **Tighter length** (author 200 → 100) | 101–200 chars pass the client; the API returns 400 keyed `author` with "between 1 and 100", which **does** land on the Author field with focus, so the user can recover. But the hint still says "Up to 200" and the counter "150 of 200 used", which contradicts the error. `quote-validators.spec.ts` ("limits match 200/1000") only checks the constants, so it doesn't catch it. |
| **Looser length** (200 → 500) | The form blocks values the API would accept, and no server message ever corrects it. |

**How to catch these:** generate the TypeScript types and limits from the API's OpenAPI document, or add a contract test against the running API. Today only `check.mjs` talks to the real API, and only for 201 and 401.
