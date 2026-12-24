import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { API_INTERCEPTORS } from '../core/http/api-interceptors';
import { NO_RETRY, RETRY_CONFIG } from '../core/http/retry.interceptor';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { AuthService } from './auth.service';
import { SignIn } from './sign-in';

describe('SignIn', () => {
  let fixture: ComponentFixture<SignIn>;
  let httpMock: HttpTestingController;

  const el = () => fixture.nativeElement as HTMLElement;
  const byTestId = (id: string) => el().querySelector(`[data-testid="${id}"]`);
  const email = () => el().querySelector('#signin-email') as HTMLInputElement;
  const password = () => el().querySelector('#signin-password') as HTMLInputElement;

  async function type(input: HTMLInputElement, value: string): Promise<void> {
    input.value = value;
    input.dispatchEvent(new Event('input'));
    await fixture.whenStable();
  }

  async function submit(): Promise<void> {
    (byTestId('sign-in-submit') as HTMLButtonElement).click();
    await fixture.whenStable();
  }

  beforeEach(async () => {
    TestBed.configureTestingModule({
      imports: [SignIn],
      providers: [
        // The app's real interceptor chain; retries off here (tested in retry.interceptor.spec.ts).
        provideHttpClient(withInterceptors(API_INTERCEPTORS)),
        provideHttpClientTesting(),
        { provide: RETRY_CONFIG, useValue: NO_RETRY },
      ],
    });
    httpMock = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(SignIn);
    await fixture.whenStable();
  });

  afterEach(() => httpMock.verify());

  it('labels both fields and has no aria-describedby before any error', () => {
    expect(el().querySelector('label[for="signin-email"]')).not.toBeNull();
    expect(el().querySelector('label[for="signin-password"]')).not.toBeNull();
    expect(email().hasAttribute('aria-describedby')).toBe(false);
    expect(email().getAttribute('aria-invalid')).toBe('false');
  });

  it('empty submit: required errors, aria wiring, focus on Email, no request', async () => {
    await submit();

    httpMock.expectNone('/api/auth/login');
    expect(email().getAttribute('aria-invalid')).toBe('true');
    expect(email().getAttribute('aria-describedby')).toBe('signin-email-error');
    expect(document.getElementById('signin-email-error')?.textContent?.trim()).toBe(
      'Email is required.',
    );
    expect(document.getElementById('signin-password-error')?.textContent?.trim()).toBe(
      'Password is required.',
    );
    expect(document.activeElement).toBe(email());
  });

  it('signs in: POSTs the credentials and AuthService holds the session', async () => {
    await type(email(), 'test@example.com');
    await type(password(), 'TestPassword123!');
    await submit();

    const req = httpMock.expectOne('/api/auth/login');
    expect(req.request.body).toEqual({ email: 'test@example.com', password: 'TestPassword123!' });
    req.flush({ access_token: 'at', refresh_token: 'rt', expires_in: 900 });
    await fixture.whenStable();

    expect(TestBed.inject(AuthService).isSignedIn()).toBe(true);
    expect(TestBed.inject(AuthService).email()).toBe('test@example.com');
  });

  it('shows the heading given by the parent', async () => {
    fixture.componentRef.setInput('heading', 'Sign in again to add quotes');
    await fixture.whenStable();
    expect(el().querySelector('#signin-heading')?.textContent?.trim()).toBe('Sign in again to add quotes');
  });

  it('a focus request made before this form existed does not move focus; a new one does', async () => {
    // Fresh component, counter already bumped earlier in the session.
    const auth = TestBed.inject(AuthService);
    auth.requestSignInFocus();
    const late = TestBed.createComponent(SignIn);
    await late.whenStable();
    const lateEmail = (late.nativeElement as HTMLElement).querySelector('#signin-email');
    expect(document.activeElement).not.toBe(lateEmail);

    auth.requestSignInFocus();
    await late.whenStable();
    expect(document.activeElement).toBe(lateEmail);
  });

  it('401: shows "Email or password is incorrect." as an alert', async () => {
    await type(email(), 'test@example.com');
    await type(password(), 'wrong');
    await submit();
    httpMock.expectOne('/api/auth/login').flush(null, { status: 401, statusText: 'Unauthorized' });
    await fixture.whenStable();

    const alert = byTestId('sign-in-error');
    expect(alert?.getAttribute('role')).toBe('alert');
    expect(alert?.textContent?.trim()).toBe('Email or password is incorrect.');
  });
});
