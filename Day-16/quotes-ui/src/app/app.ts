import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  Injector,
  afterNextRender,
  inject,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink, RouterOutlet } from '@angular/router';
import { distinctUntilChanged, filter, map, skip } from 'rxjs';
import { AuthService } from './auth/auth.service';
import { LOAD_PAGE, NavigationErrorState } from './navigation-error';

// The shell: a header shown on every route and the <router-outlet> where
// the Router puts QuotesPage, QuoteDetail, LoginPage or NotFoundPage.
@Component({
  selector: 'app-root',
  imports: [RouterOutlet, RouterLink],
  templateUrl: './app.html',
  styleUrl: './app.css',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class App {
  readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  private readonly injector = inject(Injector);
  private readonly destroyRef = inject(DestroyRef);
  private readonly loadPage = inject(LOAD_PAGE);

  // Set by handleNavigationError (app.config.ts) when a page could not be
  // opened, e.g. the lazy detail chunk did not download.
  readonly navigationError = inject(NavigationErrorState);

  constructor() {
    // Any navigation that does succeed makes the alert out of date.
    this.router.events
      .pipe(
        filter((event) => event instanceof NavigationEnd),
        takeUntilDestroyed(this.destroyRef),
      )
      .subscribe(() => this.navigationError.failedUrl.set(null));

    // A route change replaces the page without a browser page load, so a
    // screen reader would not notice it and keyboard focus would stay on a
    // link that no longer exists. When the path changes (not on the first
    // page load, and not for a query-only change such as paging, where focus
    // should stay on the Next button), move focus to the new page's <h1>.
    this.router.events
      .pipe(
        filter((event): event is NavigationEnd => event instanceof NavigationEnd),
        map((event) => event.urlAfterRedirects.split(/[?#]/)[0]),
        distinctUntilChanged(),
        skip(1),
        takeUntilDestroyed(this.destroyRef),
      )
      .subscribe(() =>
        afterNextRender(
          {
            write: () =>
              this.host.nativeElement.querySelector<HTMLElement>('[data-route-heading]')?.focus(),
          },
          { injector: this.injector },
        ),
      );
  }

  // Reload button: a full page load of the URL the user wanted. It fetches
  // the current index.html, so after a redeploy it gets the new chunk names,
  // and it lands on the page they asked for.
  reloadFailedPage(): void {
    const url = this.navigationError.failedUrl();
    if (url !== null) {
      this.loadPage(url);
    }
  }

  signOut(): void {
    this.auth.signOut();
    void this.router.navigateByUrl('/login');
  }
}
