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

  it('signs in, shows who is signed in and moves focus to that status', async () => {
    await type(email(), 'test@example.com');
    await type(password(), 'TestPassword123!');
    await submit();

    const req = httpMock.expectOne('/api/auth/login');
    expect(req.request.body).toEqual({ email: 'test@example.com', password: 'TestPassword123!' });
    req.flush({ access_token: 'at', refresh_token: 'rt', expires_in: 900 });
    await fixture.whenStable();

    expect(byTestId('signed-in')?.textContent).toContain('test@example.com');
    expect(document.activeElement).toBe(byTestId('signed-in'));
    expect(TestBed.inject(AuthService).isSignedIn()).toBe(true);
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

  it('sign out returns to the form and focuses Email', async () => {
    await type(email(), 'test@example.com');
    await type(password(), 'TestPassword123!');
    await submit();
    httpMock
      .expectOne('/api/auth/login')
      .flush({ access_token: 'at', refresh_token: 'rt', expires_in: 900 });
    await fixture.whenStable();

    (byTestId('sign-out') as HTMLButtonElement).click();
    await fixture.whenStable();
    httpMock.expectOne('/api/auth/logout').flush({});

    expect(byTestId('sign-in-form')).not.toBeNull();
    expect(document.activeElement).toBe(email());
  });
});
