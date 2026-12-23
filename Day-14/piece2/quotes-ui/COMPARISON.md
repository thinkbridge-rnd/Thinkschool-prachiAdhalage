# Day 14 — Piece 2: Signal Forms vs Reactive Forms (Piece 1)

Same Create Quote form, same API (`POST /api/quotes`, `QuoteExtensions.cs`, policy `can-edit-quotes`,
body `CreateQuoteRequest(string? Author, string? Text)`), same DOM ids, ARIA and test ids.

- Piece 1 (Reactive Forms): `Day-14/piece1/quotes-ui/src/app/create-quote/`
- Piece 2 (Signal Forms):   `Day-14/piece2/quotes-ui/src/app/create-quote/`

Angular **21.2.28**. Signal Forms is the `@angular/forms/signals` entry point of the installed
`@angular/forms`, so **no dependency was added**. Every API used is tagged **`@experimental`**
in its type definitions. Everything below was checked in the installed `.d.ts` and `.mjs` files or by a
test, not taken from memory.

## What changed and what was reused

| | Piece 2 |
|---|---|
| Rewritten | `create-quote-form.ts`, `create-quote-form.html`, `quote-validators.ts`, both specs |
| Reused unchanged | `QuoteService`, `AuthService`, `authInterceptor`, `quote.model.ts`, `app.*`, CSS |
| Moved | `requiredTrimmed` for sign-in → `auth/required-trimmed.ts` (sign-in stays on Reactive Forms; only the Create Quote form was in scope) |

## 1. Creating the form

| Reactive Forms (Piece 1) | Signal Forms (Piece 2) |
|---|---|
| `new FormGroup({ author: new FormControl('', {...}), text: ... })`; the form owns its value | `model = signal<CreateQuoteRequest>({author:'', text:''})`, then `form(model, quoteSchema, { submission })`; **the model signal is the value** (no copy) |
| Template: `[formGroup]`, `formControlName`, `(ngSubmit)` | Template: `<form [formRoot]="quoteForm">`, `[formField]="quoteForm.author"` |
| Reading the value: `form.getRawValue()` | Reading the value: `model()`, which is already typed as the request body |

## 2. Validation rules

| Piece 1 | Piece 2 |
|---|---|
| `ValidatorFn`s on each control: `requiredTrimmed`, `maxTrimmedLength(n)` | A `schema()` with `validate(path.author, ctx => …)` that returns `requiredError()` / `maxLengthError()` |
| Error = key in an object (`{ requiredTrimmed: true }`), message mapped in the component | Error = object with `kind` and `message`, so the message travels with the error |

**Built-ins that do not match the API (found in the installed code):**
- `required()` only treats `''`, `false` and `null` as empty, so `"   "` passes, while the API rejects it (`IsNullOrWhiteSpace`).
- `maxLength()` counts the untrimmed length, **and** `[formField]` copies it to the input as a native `maxlength`
  attribute, which stops typing at 200 raw characters. `Quote.Create()` trims first.

Both are therefore replaced by one custom rule, `checkTrimmed()`. Piece 1 had the same problem with
`Validators.required` / `Validators.maxLength`; neither library matches this API out of the box.

## 3. Form state

| | Piece 1 | Piece 2 |
|---|---|---|
| Touched | `control.touched` (property) | `quoteForm.author().touched()` (signal) |
| Dirty | `control.dirty` | `quoteForm.author().dirty()` |
| Pristine | `control.pristine` | **No `pristine` signal exists**, so it is derived: `computed(() => !quoteForm().dirty())` |
| Valid / invalid | `form.invalid` | `invalid()` / `valid()`, which are **not opposites**: `valid()` is also false while an async rule is pending |
| Submitting | own `SubmitState` signal | built in: `quoteForm().submitting()` |
| Reset | `form.reset()` | `quoteForm().reset(value)` clears touched and dirty and sets the value |

Pristine/dirty in use: after a save, editing the form (dirty again) clears the old "Quote saved"
message. Touched controls when errors appear, as in Piece 1.

## 4. Showing errors

Same rule in both: an error shows once the field is touched (blur, or a submit attempt).
- Piece 1: `hasError('requiredTrimmed')` → message from a map, then `getError('server')`.
- Piece 2: `state.errors()[0]?.message`. Schema errors and API errors arrive in the same list.

**API 400 errors on fields:**
- Piece 1: `control.setErrors({ server: msg })`. They are cleared when the validators re-run on the next edit.
- Piece 2: `action` **returns** `[{ kind: 'server', message, fieldTree: quoteForm.text }]` and `submit()` attaches them.
  They are stored in a `linkedSignal` whose source is the field's value, so **they clear themselves** when the
  field changes. Unit test: the 400 error disappears after typing.

## 5. Submission

| Piece 1 | Piece 2 |
|---|---|
| `submit()`: check `form.invalid`, `markAllAsTouched()`, then subscribe to the Observable | `submit()` (called by `[formRoot]`) does **mark all touched → `onInvalid` or `action`** itself |
| Own duplicate-submit guard (`if (submitting()) return`) | Built in: a second `submit()` while one runs returns `false` (checked in the code; unit test: still one request) |
| `takeUntilDestroyed` cancels the request if the component is destroyed | `action` must return a **Promise**, so the Observable becomes `firstValueFrom(...)`. **No cancellation on destroy** |
| Errors handled in `subscribe({ error })` | `action` must catch everything: if it throws, `submit()`'s promise rejects and `[formRoot]` does not handle that |

## 6. Accessibility and focus

Same markup and behaviour in both: `<label for>`, `aria-required`, dynamic `aria-invalid`,
`aria-describedby` = error id (only while rendered) + hint id, native submit button, `aria-disabled`
while saving, `role="status"` for saving/success, `role="alert"` for errors.

- **Signal Forms adds no ARIA.** `[formField]` writes `name`, `required`, `disabled`, `readonly`, `min`/`max`
  and `minLength`/`maxLength` only, so `aria-invalid` and `aria-describedby` stay manual.
- **Focus:** Piece 1 used `viewChild` element refs. Piece 2 uses `quoteForm[field]().focusBoundControl()`,
  which focuses the control bound with `[formField]`. No template refs are needed. Both run after the
  next render (`afterNextRender`), so the error text is in the DOM before focus moves.

## 7. Where Signal Forms is simpler

- The value is a plain signal typed as `CreateQuoteRequest`, with no `getRawValue()` or `nonNullable` options.
- `submit()` gives you mark-all-touched, the invalid branch, the duplicate guard and a `submitting()` signal.
- Server errors map onto fields by returning them, and they clear themselves on edit.
- `focusBoundControl()` removes the need for `viewChild` refs.
- Validation is reactive with no `updateValueAndValidity()`: `model.set()` re-runs the rules (unit test).

## 8. Where the preview feels rough, limited or different (actually met)

1. **Experimental**: every API is `@experimental`; names already changed (the directive is `[formField]`
   in 21.2, and `ValidationError.WithField` is marked deprecated in favour of `WithFieldTree`).
2. **Built-in `required()` and `maxLength()` don't fit trimmed rules**, and `maxLength()` also adds a native
   `maxlength` attribute. Custom `validate()` was needed (same as Piece 1 needed custom `ValidatorFn`s).
3. **No `pristine()` signal**; `valid()` and `invalid()` are not opposites.
4. **No ARIA wiring**: same manual work as Reactive Forms.
5. **Promise-based submission**: no request cancellation on destroy, `action` must never throw, and in unit
   tests results land after a promise chain. 10 tests copied from Piece 1 failed only for timing; they
   passed after the spec waited one more macrotask (`settle()`), with no assertion changed.
6. **Sign-in was not migrated**, so this app uses both form systems side by side.

## Not claimed

- **Not full parity with Reactive Forms in general.** Only this form's behaviour was compared: the same
  states, tested the same way.
- **Real browser + real API: checked by hand (2026-12-23).** Keyboard checked manually; axe DevTools
  scan: zero issues. Not checked with a screen reader.
- `aria-busy` on the `<form>` was kept for parity with Piece 1. It wraps the `role="status"` region, so some
  screen readers may hold back "Saving your quote…". Unverified in both pieces.

## Verification (run 2026-12-23)

- `npx ng test --watch=false`: **89 of 89 passed** (6 files), including the tests for the two focus changes below.
- `npx ng build`: **succeeded**.

## Bug found in review and fixed (Piece 2 only)

**"Try again" dropped keyboard focus to `<body>`.** The error alert, including its focused **Try again**
button, is removed while saving, so the browser sent focus to `<body>` and a keyboard or
screen-reader user had to Tab back from the top of the page. A temporary test confirmed focus went to
`BODY`, both while saving and after a second failure.
Fix: `retry()` first moves focus to **Add quote** (`#submitButton`), which stays in the DOM and shows
"Saving…". The result is still announced by `role="status"` / `role="alert"`.
The regression test failed before the fix (focus was `<body>`) and passes after it.
**Piece 1 has the same bug and was deliberately not changed.**

Two more issues found in the same review are **not fixed** (both pieces have them):
- Text typed while a save is running is erased by the reset on success.
- JavaScript `trim()` and .NET `IsNullOrWhiteSpace` disagree on U+0085 (JS keeps it, the API rejects it)
  and U+FEFF (JS removes it, the API accepts it).

## Focus after an error depends on the error (Piece 2 only)

| Error | Button in the alert | Where focus goes |
|---|---|---|
| 500, API unreachable, unexpected | **Try again** | **Add quote** (stays in the DOM, shows "Saving…") |
| 401 (not signed in / expired) | **Sign in** (no "Try again": retrying signed out only gets another 401) | **Email** field of the sign-in form; after a successful sign-in, back to **Add quote**, typed values kept |
| 403, 400 | none | unchanged (400 focuses the first invalid field) |

The quote form and the sign-in form are separate components, so they coordinate through `AuthService`
(`requestSignInFocus()`, `setReturnFocusAfterSignIn()`). A normal sign-in with no 401 before it still
moves focus to "Signed in as …". Tests: `app.spec.ts` (whole flow across both forms) and
`create-quote-form.spec.ts` (401 shows "Sign in", not "Try again", and sends nothing).
Known limit: if the user gets a 401 but signs in much later, focus still returns to "Add quote" then.
