import { ActivatedRouteSnapshot, ViewTransitionInfo } from '@angular/router';

// Passed to withViewTransitions({ onViewTransitionCreated }) in app.config.ts.
// Decides which navigations animate and in which direction; the animation
// itself is CSS (styles.css).
//
// - Only the query string changed (paging: /quotes -> /quotes?page=2):
//   no transition, the list just updates.
// - List -> detail: transition type 'to-detail' (page slides in from the right).
// - Detail -> list: transition type 'to-list' (slides in from the left).
// - Anything else (login, not found, detail -> detail): plain cross-fade.
export function onViewTransitionCreated({ transition, from, to }: ViewTransitionInfo): void {
  const fromLeaf = leaf(from);
  const toLeaf = leaf(to);

  if (fromLeaf.routeConfig === toLeaf.routeConfig && sameParams(fromLeaf, toLeaf)) {
    transition.skipTransition();
    return;
  }

  const fromPath = fromLeaf.routeConfig?.path;
  const toPath = toLeaf.routeConfig?.path;
  // types: View Transition API level 2. Older browsers without it still get
  // the cross-fade, so the optional call is enough.
  if (fromPath === 'quotes' && toPath === 'quotes/:id') {
    transition.types?.add('to-detail');
  } else if (fromPath === 'quotes/:id' && toPath === 'quotes') {
    transition.types?.add('to-list');
  }
}

function leaf(snapshot: ActivatedRouteSnapshot): ActivatedRouteSnapshot {
  let current = snapshot;
  while (current.firstChild) {
    current = current.firstChild;
  }
  return current;
}

function sameParams(a: ActivatedRouteSnapshot, b: ActivatedRouteSnapshot): boolean {
  const keys = new Set([...a.paramMap.keys, ...b.paramMap.keys]);
  return [...keys].every((key) => a.paramMap.get(key) === b.paramMap.get(key));
}
