import { HttpClient } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { Observable, map, tap } from 'rxjs';
import { API_BASE_URL } from '../core/api-base-url';

// Response of POST /api/auth/login (QuotesApi Auth/AuthExtensions.cs).
interface LoginResponse {
  access_token: string;
  refresh_token: string;
  expires_in: number;
}

interface Session {
  email: string;
  accessToken: string;
  // Kept in memory only (see SESSION_STORAGE_KEY): null after a page reload.
  refreshToken: string | null;
  // Epoch ms when the access token expires (login time + expires_in).
  expiresAt: number;
}

// Day 16: routes are guarded, so a session that vanished on every reload
// would send each refresh of /quotes/5 to /login. The session is therefore
// kept in sessionStorage: per tab, gone when the tab closes, not shared
// with other tabs. Only what the guard and authInterceptor need is stored
// (email, access token, expiry). The refresh token stays in memory.
// Trade-off: any script running in this page (XSS) can read sessionStorage.
// The API still checks every token, so this is convenience, not security.
export const SESSION_STORAGE_KEY = 'quotes-ui.session';

type StoredSession = Pick<Session, 'email' | 'accessToken' | 'expiresAt'>;

// Holds the QuotesApi session. The access token is valid for 15 minutes;
// when the API answers 401 the caller clears the session and the user
// signs in again. hasValidSession() also drops a session whose expiry time
// has passed, so the route guard does not let an expired session through.
@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly http = inject(HttpClient);
  // Day 17: '' in development (proxy), the deployed API's origin in production.
  private readonly apiBaseUrl = inject(API_BASE_URL);
  private readonly session = signal<Session | null>(restoreSession());

  readonly isSignedIn = computed(() => this.session() !== null);
  readonly email = computed(() => this.session()?.email ?? null);

  accessToken(): string | null {
    return this.session()?.accessToken ?? null;
  }

  // Used by authGuard. True while a session exists and its access token has
  // not expired by the clock. An expired session is cleared here.
  hasValidSession(): boolean {
    const session = this.session();
    if (session === null) {
      return false;
    }
    if (Date.now() >= session.expiresAt) {
      this.clearSession();
      return false;
    }
    return true;
  }

  // POST /api/auth/login: 200 with tokens, 400 for a blank email or
  // password, 401 for a wrong email or password (both have no body).
  signIn(email: string, password: string): Observable<void> {
    return this.http.post<LoginResponse>(`${this.apiBaseUrl}/api/auth/login`, { email, password }).pipe(
      tap((response) =>
        this.setSession({
          email,
          accessToken: response.access_token,
          refreshToken: response.refresh_token,
          expiresAt: Date.now() + response.expires_in * 1000,
        }),
      ),
      map(() => undefined),
    );
  }

  // Forgets the session at once and asks the API to revoke the refresh
  // token (POST /api/auth/logout). A failed logout call changes nothing
  // for the user: the access token is already gone from this app. After a
  // reload there is no refresh token to revoke (it is not stored).
  signOut(): void {
    const session = this.session();
    this.setSession(null);
    if (session?.refreshToken) {
      this.http
        .post(`${this.apiBaseUrl}/api/auth/logout`, { refreshToken: session.refreshToken })
        .subscribe({ error: () => undefined });
    }
  }

  // The API rejected the access token (401): expired or invalid.
  clearSession(): void {
    this.setSession(null);
  }

  private setSession(session: Session | null): void {
    this.session.set(session);
    writeStoredSession(session);
  }

  // ---- Focus hand-off between the quote form and the sign-in form ----
  // They are separate components, so they coordinate through this service.

  // Bumped when a form asks the sign-in form to take keyboard focus
  // (the "Sign in" button in the quote form's 401 alert).
  readonly signInFocusRequests = signal(0);

  // Where focus should go after the next successful sign-in, set by a form
  // whose request got a 401.
  private returnFocus: (() => void) | null = null;

  requestSignInFocus(): void {
    this.signInFocusRequests.update((n) => n + 1);
  }

  setReturnFocusAfterSignIn(focus: () => void): void {
    this.returnFocus = focus;
  }

  // Returns the pending hand-back (once) and clears it.
  takeReturnFocusAfterSignIn(): (() => void) | null {
    const focus = this.returnFocus;
    this.returnFocus = null;
    return focus;
  }
}

// ---- sessionStorage helpers. Storage can be missing or throw (privacy
// modes, quota), so every access is guarded; failure means "signed out".

function restoreSession(): Session | null {
  try {
    const raw = globalThis.sessionStorage?.getItem(SESSION_STORAGE_KEY);
    if (!raw) {
      return null;
    }
    const stored: unknown = JSON.parse(raw);
    if (!isStoredSession(stored) || Date.now() >= stored.expiresAt) {
      globalThis.sessionStorage.removeItem(SESSION_STORAGE_KEY);
      return null;
    }
    return { ...stored, refreshToken: null };
  } catch {
    return null;
  }
}

function writeStoredSession(session: Session | null): void {
  try {
    if (session === null) {
      globalThis.sessionStorage?.removeItem(SESSION_STORAGE_KEY);
      return;
    }
    const stored: StoredSession = {
      email: session.email,
      accessToken: session.accessToken,
      expiresAt: session.expiresAt,
    };
    globalThis.sessionStorage?.setItem(SESSION_STORAGE_KEY, JSON.stringify(stored));
  } catch {
    // Not stored: the session still works until the next reload.
  }
}

function isStoredSession(value: unknown): value is StoredSession {
  if (typeof value !== 'object' || value === null) {
    return false;
  }
  const v = value as Record<string, unknown>;
  return (
    typeof v['email'] === 'string' &&
    typeof v['accessToken'] === 'string' &&
    v['accessToken'].trim() !== '' &&
    typeof v['expiresAt'] === 'number' &&
    Number.isFinite(v['expiresAt'])
  );
}
