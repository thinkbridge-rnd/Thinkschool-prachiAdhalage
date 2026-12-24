import { ChangeDetectionStrategy, Component, effect, inject } from '@angular/core';
import { ActivatedRoute, Router } from '@angular/router';
import { AuthService } from '../auth/auth.service';
import { safeReturnUrl } from '../auth/return-url';
import { SignIn } from '../auth/sign-in';

// The /login route: the existing SignIn form on its own page. authGuard
// sends signed-out users here with ?returnUrl=<where they wanted to go>.
@Component({
  selector: 'app-login-page',
  imports: [SignIn],
  template: `
    <h1 tabindex="-1" data-route-heading>Sign in</h1>
    <p class="intro">Sign in with your Quotes API account to see and add quotes.</p>
    @if (!auth.isSignedIn()) {
      <app-sign-in heading="Your account" />
    }
  `,
  styles: `
    .intro {
      color: #59636e;
    }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class LoginPage {
  readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);

  constructor() {
    // A focus hand-back left over from a 401 on the quotes page would point
    // at a form that no longer exists.
    this.auth.takeReturnFocusAfterSignIn();

    // Signed in (just now, or already when /login was opened): go to the
    // page the guard stopped, or /quotes. replaceUrl keeps /login out of
    // history, so Back does not return to the sign-in page.
    effect(() => {
      if (this.auth.isSignedIn()) {
        const returnUrl = safeReturnUrl(this.route.snapshot.queryParamMap.get('returnUrl'));
        void this.router.navigateByUrl(returnUrl, { replaceUrl: true });
      }
    });
  }
}
