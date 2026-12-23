import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import {
  HttpTestingController,
  TestRequest,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { AuthService } from '../auth/auth.service';
import { Quote } from '../quote.model';
import { CreateQuoteForm } from './create-quote-form';

const CREATED: Quote = {
  id: 42,
  ownerId: '1',
  author: 'Steve Jobs',
  text: 'Stay hungry, stay foolish.',
  isDeleted: false,
  createdAt: '2026-12-22T10:15:00Z',
};

describe('CreateQuoteForm', () => {
  let fixture: ComponentFixture<CreateQuoteForm>;
  let component: CreateQuoteForm;
  let httpMock: HttpTestingController;

  const el = () => fixture.nativeElement as HTMLElement;
  const byTestId = (id: string) => el().querySelector(`[data-testid="${id}"]`);
  const author = () => el().querySelector('#quote-author') as HTMLInputElement;
  const text = () => el().querySelector('#quote-text') as HTMLTextAreaElement;
  const submitButton = () => byTestId('create-submit') as HTMLButtonElement;

  async function type(input: HTMLInputElement | HTMLTextAreaElement, value: string): Promise<void> {
    input.value = value;
    input.dispatchEvent(new Event('input'));
    await fixture.whenStable();
  }

  async function blur(input: HTMLElement): Promise<void> {
    input.dispatchEvent(new Event('blur'));
    await fixture.whenStable();
  }

  async function clickSubmit(): Promise<void> {
    submitButton().click();
    await fixture.whenStable();
  }

  function expectCreateRequest(): TestRequest {
    return httpMock.expectOne((r) => r.method === 'POST' && r.url === '/api/quotes');
  }

  // aria-describedby must only list ids of elements that exist.
  function expectDescribedByResolves(input: HTMLElement): void {
    const ids = (input.getAttribute('aria-describedby') ?? '').split(' ').filter(Boolean);
    expect(ids.length).toBeGreaterThan(0);
    for (const id of ids) {
      expect(document.getElementById(id), `#${id} referenced by aria-describedby`).not.toBeNull();
    }
  }

  async function fillValid(): Promise<void> {
    await type(author(), 'Steve Jobs');
    await type(text(), 'Stay hungry, stay foolish.');
  }

  beforeEach(async () => {
    TestBed.configureTestingModule({
      imports: [CreateQuoteForm],
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    httpMock = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(CreateQuoteForm);
    component = fixture.componentInstance;
    await fixture.whenStable();
  });

  afterEach(() => httpMock.verify());

  // ---------------- Labels and initial ARIA ----------------

  it('associates every field with a label through for/id', () => {
    for (const id of ['quote-author', 'quote-text']) {
      const label = el().querySelector(`label[for="${id}"]`);
      expect(label, `label for #${id}`).not.toBeNull();
      expect(document.getElementById(id)).not.toBeNull();
    }
    expect(el().querySelector('label[for="quote-author"]')?.textContent?.trim()).toBe('Author');
    expect(el().querySelector('label[for="quote-text"]')?.textContent?.trim()).toBe('Quote text');
  });

  it('starts valid-looking: aria-invalid="false", described by the hint only, no error elements', () => {
    expect(author().getAttribute('aria-invalid')).toBe('false');
    expect(text().getAttribute('aria-invalid')).toBe('false');
    expect(author().getAttribute('aria-describedby')).toBe('quote-author-hint');
    expect(text().getAttribute('aria-describedby')).toBe('quote-text-hint');
    expectDescribedByResolves(author());
    expectDescribedByResolves(text());
    expect(byTestId('author-error')).toBeNull();
    expect(byTestId('text-error')).toBeNull();
    expect(author().getAttribute('aria-required')).toBe('true');
    expect(text().getAttribute('aria-required')).toBe('true');
  });

  it('uses a native submit button inside the form (Enter and Space work natively)', () => {
    expect(submitButton().tagName).toBe('BUTTON');
    expect(submitButton().type).toBe('submit');
    expect(submitButton().closest('form')).toBe(el().querySelector('form'));
  });

  // ---------------- Empty state ----------------

  it('empty submit: sends nothing, shows both required errors and focuses Author', async () => {
    await clickSubmit();

    httpMock.expectNone('/api/quotes');
    expect(byTestId('author-error')?.textContent?.trim()).toBe('Author is required.');
    expect(byTestId('text-error')?.textContent?.trim()).toBe('Quote text is required.');
    expect(author().getAttribute('aria-invalid')).toBe('true');
    expect(text().getAttribute('aria-invalid')).toBe('true');
    expect(author().getAttribute('aria-describedby')).toBe('quote-author-error quote-author-hint');
    expect(text().getAttribute('aria-describedby')).toBe('quote-text-error quote-text-hint');
    expectDescribedByResolves(author());
    expectDescribedByResolves(text());
    expect(document.activeElement).toBe(author());
  });

  it('focuses Quote text when Author is valid and only Quote text is invalid', async () => {
    await type(author(), 'Seneca');
    await clickSubmit();

    httpMock.expectNone('/api/quotes');
    expect(byTestId('author-error')).toBeNull();
    expect(author().getAttribute('aria-invalid')).toBe('false');
    expect(document.activeElement).toBe(text());
  });

  it('pressing Enter in the Author field submits the form and runs the same validation', async () => {
    const form = el().querySelector('form') as HTMLFormElement;
    form.dispatchEvent(new Event('submit'));
    await fixture.whenStable();

    expect(byTestId('author-error')).not.toBeNull();
    expect(document.activeElement).toBe(author());
  });

  // ---------------- Invalid state ----------------

  it('treats whitespace-only values as missing (IsNullOrWhiteSpace)', async () => {
    await type(author(), '   ');
    await type(text(), '\n\t ');
    await clickSubmit();

    httpMock.expectNone('/api/quotes');
    expect(byTestId('author-error')?.textContent?.trim()).toBe('Author is required.');
    expect(byTestId('text-error')?.textContent?.trim()).toBe('Quote text is required.');
  });

  it('shows the API length messages for 201 / 1001 trimmed characters', async () => {
    await type(author(), 'a'.repeat(201));
    await type(text(), 'b'.repeat(1001));
    await clickSubmit();

    httpMock.expectNone('/api/quotes');
    expect(byTestId('author-error')?.textContent?.trim()).toBe(
      'Author must be between 1 and 200 characters.',
    );
    expect(byTestId('text-error')?.textContent?.trim()).toBe(
      'Quote text must be between 1 and 1000 characters.',
    );
    expect(document.activeElement).toBe(author());
  });

  it('accepts exactly 200 / 1000 characters, even with spaces around them', async () => {
    await type(author(), `  ${'a'.repeat(200)}  `);
    await type(text(), `  ${'b'.repeat(1000)}  `);
    await clickSubmit();

    expect(byTestId('author-error')).toBeNull();
    expect(byTestId('text-error')).toBeNull();
    expectCreateRequest().flush(CREATED, { status: 201, statusText: 'Created' });
  });

  it('shows the trimmed length in the hint', async () => {
    await type(author(), '  Seneca  ');
    expect(el().querySelector('#quote-author-hint')?.textContent).toContain('6 of 200 used.');
  });

  it('shows a field error after the user leaves the field, not while it is untouched', async () => {
    await type(author(), '');
    expect(byTestId('author-error')).toBeNull();

    await blur(author());
    expect(byTestId('author-error')?.textContent?.trim()).toBe('Author is required.');
    expect(author().getAttribute('aria-invalid')).toBe('true');

    await type(author(), 'Seneca');
    expect(byTestId('author-error')).toBeNull();
    expect(author().getAttribute('aria-invalid')).toBe('false');
    expect(author().getAttribute('aria-describedby')).toBe('quote-author-hint');
  });

  // ---------------- Submitting state ----------------

  it('POSTs exactly { author, text } to /api/quotes', async () => {
    await fillValid();
    await clickSubmit();

    const req = expectCreateRequest();
    expect(req.request.body).toEqual({ author: 'Steve Jobs', text: 'Stay hungry, stay foolish.' });
    expect(Object.keys(req.request.body as object).sort()).toEqual(['author', 'text']);
    req.flush(CREATED, { status: 201, statusText: 'Created' });
  });

  it('while saving: shows progress, marks the form busy and ignores more submits', async () => {
    await fillValid();
    await clickSubmit();
    const req = expectCreateRequest();

    expect(submitButton().textContent?.trim()).toBe('Saving…');
    expect(submitButton().getAttribute('aria-disabled')).toBe('true');
    expect(submitButton().disabled).toBe(false); // stays focusable
    expect(el().querySelector('form')?.getAttribute('aria-busy')).toBe('true');
    expect(byTestId('create-status')?.textContent).toContain('Saving your quote');

    await clickSubmit(); // second click
    (el().querySelector('form') as HTMLFormElement).dispatchEvent(new Event('submit')); // Enter
    await fixture.whenStable();
    httpMock.expectNone('/api/quotes'); // still only the first request

    req.flush(CREATED, { status: 201, statusText: 'Created' });
    await fixture.whenStable();
    expect(submitButton().getAttribute('aria-disabled')).toBeNull();
    expect(el().querySelector('form')?.getAttribute('aria-busy')).toBeNull();
  });

  // ---------------- Success state ----------------

  it('on 201: announces success, clears the form and emits the created quote', async () => {
    const emitted: Quote[] = [];
    component.created.subscribe((q) => emitted.push(q));

    await fillValid();
    await clickSubmit();
    expectCreateRequest().flush(CREATED, { status: 201, statusText: 'Created' });
    await fixture.whenStable();

    const status = byTestId('create-status');
    expect(status?.getAttribute('role')).toBe('status');
    expect(byTestId('create-success')?.textContent).toContain('Quote saved');
    expect(byTestId('create-success')?.textContent).toContain('(id 42)');
    expect(author().value).toBe('');
    expect(text().value).toBe('');
    expect(byTestId('author-error')).toBeNull(); // reset form is untouched again
    expect(emitted).toEqual([CREATED]);
  });

  // ---------------- Server-error state ----------------

  it('400 ValidationProblem: puts the API message on the field and focuses it', async () => {
    await fillValid();
    await clickSubmit();
    expectCreateRequest().flush(
      {
        title: 'One or more validation errors occurred.',
        status: 400,
        errors: { text: ['Quote text must be between 1 and 1000 characters.'] },
      },
      { status: 400, statusText: 'Bad Request' },
    );
    await fixture.whenStable();

    expect(byTestId('text-error')?.textContent?.trim()).toBe(
      'Quote text must be between 1 and 1000 characters.',
    );
    expect(text().getAttribute('aria-invalid')).toBe('true');
    expectDescribedByResolves(text());
    expect(byTestId('author-error')).toBeNull();
    expect(byTestId('create-error')?.textContent).toContain('Fix the highlighted fields');
    expect(byTestId('create-retry')).toBeNull();
    expect(document.activeElement).toBe(text());

    await type(text(), 'A new text'); // editing re-runs the validators
    expect(byTestId('text-error')).toBeNull();
  });

  it('401: tells the user to sign in, clears the session and allows a retry', async () => {
    const auth = TestBed.inject(AuthService);
    auth.signIn('test@example.com', 'pw').subscribe();
    httpMock
      .expectOne('/api/auth/login')
      .flush({ access_token: 'at', refresh_token: 'rt', expires_in: 900 });
    expect(auth.isSignedIn()).toBe(true);

    await fillValid();
    await clickSubmit();
    expectCreateRequest().flush(null, { status: 401, statusText: 'Unauthorized' });
    await fixture.whenStable();

    const alert = byTestId('create-error');
    expect(alert?.getAttribute('role')).toBe('alert');
    expect(alert?.textContent).toContain('not signed in, or your session has expired');
    expect(auth.isSignedIn()).toBe(false);
    expect(author().value).toBe('Steve Jobs'); // the typed values are kept

    (byTestId('create-retry') as HTMLButtonElement).click();
    await fixture.whenStable();
    const retry = expectCreateRequest();
    expect(retry.request.body).toEqual({
      author: 'Steve Jobs',
      text: 'Stay hungry, stay foolish.',
    });
    retry.flush(CREATED, { status: 201, statusText: 'Created' });
  });

  it('401 then sign in again: the stale "not signed in" alert is removed, values kept', async () => {
    const auth = TestBed.inject(AuthService);
    await fillValid();
    await clickSubmit();
    expectCreateRequest().flush(null, { status: 401, statusText: 'Unauthorized' });
    await fixture.whenStable();
    expect(byTestId('create-error')?.textContent).toContain('not signed in');

    auth.signIn('test@example.com', 'pw').subscribe();
    httpMock
      .expectOne('/api/auth/login')
      .flush({ access_token: 'at', refresh_token: 'rt', expires_in: 900 });
    await fixture.whenStable();

    // Signed in now: an alert still saying "You are not signed in" would be false.
    expect(byTestId('create-error')).toBeNull();
    expect(author().value).toBe('Steve Jobs');
    expect(text().value).toBe('Stay hungry, stay foolish.');
  });

  it('signing in does not hide an error that is not about signing in (500)', async () => {
    const auth = TestBed.inject(AuthService);
    await fillValid();
    await clickSubmit();
    expectCreateRequest().flush(null, { status: 500, statusText: 'Server Error' });
    await fixture.whenStable();
    expect(byTestId('create-error')).not.toBeNull();

    auth.signIn('test@example.com', 'pw').subscribe();
    httpMock
      .expectOne('/api/auth/login')
      .flush({ access_token: 'at', refresh_token: 'rt', expires_in: 900 });
    await fixture.whenStable();

    expect(byTestId('create-error')).not.toBeNull();
  });

  it('403: explains the missing permission and offers no retry', async () => {
    await fillValid();
    await clickSubmit();
    expectCreateRequest().flush(null, { status: 403, statusText: 'Forbidden' });
    await fixture.whenStable();

    expect(byTestId('create-error')?.textContent).toContain(
      'does not have permission to add quotes',
    );
    expect(byTestId('create-retry')).toBeNull();
  });

  it('500: shows a generic message, never the response details, and allows a retry', async () => {
    await fillValid();
    await clickSubmit();
    expectCreateRequest().flush(
      {
        title: 'An unexpected error occurred.',
        status: 500,
        detail: 'SqlException: secret connection details',
      },
      { status: 500, statusText: 'Internal Server Error' },
    );
    await fixture.whenStable();

    const alert = byTestId('create-error');
    expect(alert?.textContent).toContain('Something went wrong while saving the quote');
    expect(el().textContent).not.toContain('SqlException');
    expect(el().textContent).not.toContain('An unexpected error occurred.');
    expect(byTestId('create-retry')).not.toBeNull();

    (byTestId('create-retry') as HTMLButtonElement).click();
    await fixture.whenStable();
    expectCreateRequest().flush(CREATED, { status: 201, statusText: 'Created' });
    await fixture.whenStable();
    expect(byTestId('create-error')).toBeNull();
    expect(byTestId('create-success')).not.toBeNull();
  });

  it('API unreachable (status 0): says so and allows a retry', async () => {
    await fillValid();
    await clickSubmit();
    expectCreateRequest().error(new ProgressEvent('error'), { status: 0, statusText: '' });
    await fixture.whenStable();

    expect(byTestId('create-error')?.textContent).toContain('Cannot reach the Quotes API');
    expect(byTestId('create-retry')).not.toBeNull();
  });
});
