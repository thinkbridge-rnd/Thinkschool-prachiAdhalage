import { ActivatedRouteSnapshot, Route, ViewTransitionInfo, convertToParamMap } from '@angular/router';
import { routes } from './app.routes';
import { onViewTransitionCreated } from './view-transitions';

// Minimal stand-ins: the function only reads routeConfig, paramMap and
// firstChild of the snapshots, and calls skipTransition / types.add.
function snapshot(path: string, params: Record<string, string> = {}): ActivatedRouteSnapshot {
  const routeConfig = routes.find((r) => r.path === path) as Route;
  const leaf = { routeConfig, paramMap: convertToParamMap(params), firstChild: null };
  return { routeConfig: null, paramMap: convertToParamMap({}), firstChild: leaf } as unknown as ActivatedRouteSnapshot;
}

function fakeTransition() {
  const types = new Set<string>();
  const transition = { skipTransition: vi.fn(), types } as unknown as ViewTransition;
  return { transition, types, skipTransition: transition.skipTransition as ReturnType<typeof vi.fn> };
}

describe('onViewTransitionCreated', () => {
  it("list -> detail is typed 'to-detail'", () => {
    const t = fakeTransition();
    onViewTransitionCreated({ transition: t.transition, from: snapshot('quotes'), to: snapshot('quotes/:id', { id: '2' }) } as ViewTransitionInfo);
    expect([...t.types]).toEqual(['to-detail']);
    expect(t.skipTransition).not.toHaveBeenCalled();
  });

  it("detail -> list is typed 'to-list'", () => {
    const t = fakeTransition();
    onViewTransitionCreated({ transition: t.transition, from: snapshot('quotes/:id', { id: '2' }), to: snapshot('quotes') } as ViewTransitionInfo);
    expect([...t.types]).toEqual(['to-list']);
  });

  it('a query-only change (paging) skips the transition', () => {
    const t = fakeTransition();
    onViewTransitionCreated({ transition: t.transition, from: snapshot('quotes'), to: snapshot('quotes') } as ViewTransitionInfo);
    expect(t.skipTransition).toHaveBeenCalled();
  });

  it('detail -> another detail and login -> list just cross-fade (no type, not skipped)', () => {
    const a = fakeTransition();
    onViewTransitionCreated({ transition: a.transition, from: snapshot('quotes/:id', { id: '1' }), to: snapshot('quotes/:id', { id: '2' }) } as ViewTransitionInfo);
    expect(a.types.size).toBe(0);
    expect(a.skipTransition).not.toHaveBeenCalled();

    const b = fakeTransition();
    onViewTransitionCreated({ transition: b.transition, from: snapshot('login'), to: snapshot('quotes') } as ViewTransitionInfo);
    expect(b.types.size).toBe(0);
    expect(b.skipTransition).not.toHaveBeenCalled();
  });

  it('works in a browser without transition types (older View Transition API)', () => {
    const transition = { skipTransition: vi.fn() } as unknown as ViewTransition;
    expect(() =>
      onViewTransitionCreated({ transition, from: snapshot('quotes'), to: snapshot('quotes/:id', { id: '2' }) } as ViewTransitionInfo),
    ).not.toThrow();
  });
});
