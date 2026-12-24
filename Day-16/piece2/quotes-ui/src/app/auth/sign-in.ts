import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  EnvironmentInjector,
  Injector,
  afterNextRender,
  effect,
  inject,
  input,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FormControl, FormGroup, ReactiveFormsModule } from '@angular/forms';
import { requiredTrimmed } from './required-trimmed';
import { AuthService } from './auth.service';
import { ApiError } from '../core/http/api-error';

type SignInField = 'email' | 'password';
const FIELD_ORDER: readonly SignInField[] = ['email', 'password'];

// POST /api/auth/login only checks that email and password are not blank
// (string.IsNullOrWhiteSpace -> 400), so these are the only client rules.
const REQUIRED_MESSAGES: Record<SignInField, string> = {
  email: 'Email is required.',
  password: 'Password is required.',
};

// The sign-in form. Used by LoginPage (/login) and, after a 401 on save,
// inline on the quotes page so typed quote values are kept. The parent
// removes it once signed in; the signed-in email and "Sign out" are in the
// app header (App), so they are visible on every page.
@Component({
  selector: 'app-sign-in',
  imports: [ReactiveFormsModule],
  templateUrl: './sign-in.html',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SignIn {
  readonly auth = inject(AuthService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly injector = inject(Injector);
  // Outlives this component, which is removed as soon as sign-in succeeds.
  private readonly environmentInjector = inject(EnvironmentInjector);

  readonly heading = input('Sign in');

  readonly form = new FormGroup({
    email: new FormControl('', { nonNullable: true, validators: [requiredTrimmed] }),
    password: new FormControl('', { nonNullable: true, validators: [requiredTrimmed] }),
  });

  readonly signingIn = signal(false);
  readonly errorMessage = signal<string | null>(null);

  private readonly emailInput = viewChild<ElementRef<HTMLInputElement>>('emailInput');
  private readonly passwordInput = viewChild<ElementRef<HTMLInputElement>>('passwordInput');

  constructor() {
    // Another form asked for sign-in (the "Sign in" button in the quote
    // form's 401 alert): move keyboard focus to Email. The counter lives in
    // the root AuthService and this form can be created after it was already
    // bumped, so only a request made after creation moves focus.
    const requestsAtCreation = untracked(this.auth.signInFocusRequests);
    effect(() => {
      if (this.auth.signInFocusRequests() === requestsAtCreation) {
        return;
      }
      untracked(() => this.focusAfterRender(this.emailInput));
    });
  }

  fieldError(field: SignInField): string | null {
    const control = this.form.controls[field];
    return control.invalid && control.touched ? REQUIRED_MESSAGES[field] : null;
  }

  describedBy(field: SignInField): string | null {
    return this.fieldError(field) === null ? null : `signin-${field}-error`;
  }

  submit(): void {
    if (this.signingIn()) {
      return;
    }
    if (this.form.invalid) {
      this.form.markAllAsTouched();
      const first = FIELD_ORDER.find((field) => this.form.controls[field].invalid);
      this.focusAfterRender(first === 'email' ? this.emailInput : this.passwordInput);
      return;
    }

    const { email, password } = this.form.getRawValue();
    this.signingIn.set(true);
    this.errorMessage.set(null);
    this.auth
      .signIn(email, password)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => {
          this.signingIn.set(false);
          this.form.reset();
          // After a 401 elsewhere, focus goes back to that form's submit
          // button. Registered on the environment injector: this component
          // is destroyed in the same render, which would cancel a hook
          // registered on its own injector. Otherwise the parent decides
          // (LoginPage navigates; App focuses the new page's heading).
          const returnFocus = this.auth.takeReturnFocusAfterSignIn();
          if (returnFocus) {
            afterNextRender({ write: returnFocus }, { injector: this.environmentInjector });
          }
        },
        error: (error: unknown) => {
          this.signingIn.set(false);
          this.errorMessage.set(describeSignInError(error));
        },
      });
  }

  private focusAfterRender(target: () => ElementRef<HTMLElement> | undefined): void {
    afterNextRender({ write: () => target()?.nativeElement.focus() }, { injector: this.injector });
  }
}

// error is an ApiError (errorInterceptor). Login is a POST, so it is never retried.
function describeSignInError(error: unknown): string {
  if (error instanceof ApiError) {
    if (error.kind === 'unauthorized') {
      // POST /api/auth/login answers 401 for a wrong email or password.
      return 'Email or password is incorrect.';
    }
    if (error.kind === 'network') {
      return 'Cannot reach the Quotes API. Check that it is running, then try again.';
    }
  }
  return 'Sign-in failed. Please try again.';
}
