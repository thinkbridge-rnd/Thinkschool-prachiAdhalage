# Day 14 — Reactive Forms + Accessibility

The Day-13 quotes UI (copied from `Day-13/quotes-ui`) gains an accessible **Add a quote** form,
built with Angular Reactive Forms. It posts to `POST /api/quotes` on QuotesApi `Day-12/piece2`.

## Backend contract (source of truth)

| | |
|---|---|
| Endpoint | `POST /api/quotes`, `QuoteExtensions.cs`, `.RequireAuthorization("can-edit-quotes")` |
| Body | `CreateQuoteRequest(string? Author, string? Text)`: exactly `{ "author", "text" }` |
| Set by the server | `id`, `ownerId` (JWT `NameIdentifier`), `createdAt` (`IClock`), `isDeleted` |
| 1. Shape | `QuoteRequestValidator`: `IsNullOrWhiteSpace` → `Author is required.` / `Quote text is required.` (all errors at once) |
| 2. Domain | `Quote.Create()`: trims, then author 1–200, text 1–1000 → `Author must be between 1 and 200 characters.` / `Quote text must be between 1 and 1000 characters.` (first failure only) |
| 201 | Created quote JSON, `Location: /api/quotes/{id}` |
| 400 | ValidationProblem `{ errors: { author: [...], text: [...] } }` |
| 401 / 403 | No or expired token / no `quotes.write`, empty body |

Checked against the running API with curl, including the exact messages and that `Quote.Create`
reports only the author error when both fields are too long.

## Files

| File | Status | Purpose |
|---|---|---|
| `src/app/create-quote/quote-validators.ts` | new | `requiredTrimmed`, `maxTrimmedLength(n)`, `AUTHOR_MAX_LENGTH`, `TEXT_MAX_LENGTH` |
| `src/app/create-quote/create-quote-form.ts/.html/.css` | new | The form: validation, ARIA, focus, submit states |
| `src/app/auth/auth.service.ts` | new | Login/logout against QuotesApi, session kept in memory |
| `src/app/auth/auth.interceptor.ts` | new | Adds `Authorization: Bearer …` to `/api/` requests while signed in |
| `src/app/auth/sign-in.ts/.html` | new | Accessible sign-in form (`POST /api/auth/login`) |
| `src/app/quote.model.ts` | changed | `CreateQuoteRequest` |
| `src/app/quote.service.ts` | changed | `createQuote()` |
| `src/app/app.config.ts` | changed | `withInterceptors([authInterceptor])` |
| `src/app/app.ts/.html/.css` | changed | Renders the section; reloads the list after a create |
| `src/styles.css` | changed | `:focus-visible` ring, shared field and error styles |
| `*.spec.ts` (4 new, `app.spec.ts` +1 test) | new/changed | Unit tests |
| `../a11y-check/` | new | Real-browser keyboard + axe script (separate package) |

## Run

```powershell
# 1. API (Development, so test@example.com / TestPassword123! exists)
cd C:\Users\Prachi\thinkschool\Day-12\piece2\QuotesApi
dotnet run

# 2. UI (proxy /api -> http://localhost:5130)
cd C:\Users\Prachi\thinkschool\Day-14\piece1\quotes-ui
npm ci
npm start            # http://localhost:4200 (use: npx ng serve --port 4300 if 4200 is busy)

# Tests / build
npx ng test --watch=false
npx ng build

# Real-browser checks (needs the API and the UI on :4300 running, and Chrome installed)
cd C:\Users\Prachi\thinkschool\Day-14\piece1\a11y-check
npm install
npm run check
```

`npm run check` creates one real quote. It prints `CREATED_ID=<n>`: delete it afterwards with
`DELETE /api/quotes/<n>` (signed in as the test user).

## Manual checklist

**States**
- [ ] Empty: press **Add quote** → both "… is required." errors, focus on **Author**.
- [ ] Whitespace only (`"   "`) → "required" message, not the length message.
- [ ] Author of 201 characters → `Author must be between 1 and 200 characters.`; 200 characters with spaces around → accepted.
- [ ] Signed out, valid values → alert "You are not signed in…", values kept.
- [ ] Sign in (`test@example.com` / `TestPassword123!`) → "Signed in as …", focus on that text.
- [ ] Submit → button shows "Saving…" briefly; DevTools → Network shows one POST even if you press Enter repeatedly (use throttling "Slow 4G" to see it).
- [ ] Success → "Quote saved: … (id N)", form cleared, list reloads.
- [ ] Server error: stop the API and submit → "Cannot reach the Quotes API…" with **Try again**; start the API, press **Try again**.

**Keyboard (no mouse)**
- [ ] Tab: Email → Password → Sign in → Author → Quote text → Add quote → search → list. Shift+Tab goes back.
- [ ] Every focused element has a blue 3px outline.
- [ ] Enter in Author submits. Enter and Space on **Add quote** submit. Enter in Quote text adds a new line.

**Screen reader (NVDA, free: https://www.nvaccess.org/download/)**
1. Start NVDA (Ctrl+Alt+N), open the app in Chrome or Firefox.
2. Tab to **Add quote** and press Enter with the form empty.
3. Expect: "Author, edit, invalid entry, required, Author is required. Up to 200 characters…".
4. Tab to Quote text: same pattern with "Quote text is required.".
5. Sign out and submit valid values: NVDA reads the alert "You are not signed in…" without moving focus.
6. Sign in and submit: NVDA announces "Saving your quote…" and then "Quote saved…" (role="status").
7. Insert+F7 → Form fields: every field is listed with its label.

**axe DevTools (browser extension)**: install "axe DevTools – Web Accessibility Testing",
open DevTools → axe DevTools → Scan, once with the form empty, once after an empty submit,
and once after a success.
