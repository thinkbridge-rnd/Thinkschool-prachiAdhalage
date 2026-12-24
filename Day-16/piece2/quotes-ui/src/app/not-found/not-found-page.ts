import { ChangeDetectionStrategy, Component } from '@angular/core';
import { RouterLink } from '@angular/router';

// Fallback ("**") for any URL the app has no route for. Shown in place,
// keeping the URL, so the user can see what they typed.
@Component({
  selector: 'app-not-found-page',
  imports: [RouterLink],
  template: `
    <h1 tabindex="-1" data-route-heading>Page not found</h1>
    <p data-testid="not-found">There is no page at this address.</p>
    <p><a routerLink="/quotes">Go to the quotes list</a></p>
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class NotFoundPage {}
