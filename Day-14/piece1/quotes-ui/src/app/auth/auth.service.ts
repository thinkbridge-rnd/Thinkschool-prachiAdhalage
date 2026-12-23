import { HttpClient } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { Observable, map, tap } from 'rxjs';

// Response of POST /api/auth/login (QuotesApi Auth/AuthExtensions.cs).
interface LoginResponse {
  access_token: string;
  refresh_token: string;
  expires_in: number;
}

interface Session {
  email: string;
  accessToken: string;
  refreshToken: string;
}

// Holds the QuotesApi session in memory only (not localStorage), so it is
// gone after a page reload and cannot be read by other scripts from storage.
// The access token is valid for 15 minutes; when the API answers 401 the
// caller clears the session and the user signs in again.
@Injectable({ providedIn: 'root' })
export class AuthService {
  private readonly http = inject(HttpClient);
  private readonly session = signal<Session | null>(null);

  readonly isSignedIn = computed(() => this.session() !== null);
  readonly email = computed(() => this.session()?.email ?? null);

  accessToken(): string | null {
    return this.session()?.accessToken ?? null;
  }

  // POST /api/auth/login: 200 with tokens, 400 for a blank email or
  // password, 401 for a wrong email or password (both have no body).
  signIn(email: string, password: string): Observable<void> {
    return this.http.post<LoginResponse>('/api/auth/login', { email, password }).pipe(
      tap((response) =>
        this.session.set({
          email,
          accessToken: response.access_token,
          refreshToken: response.refresh_token,
        }),
      ),
      map(() => undefined),
    );
  }

  // Forgets the session at once and asks the API to revoke the refresh
  // token (POST /api/auth/logout). A failed logout call changes nothing
  // for the user: the access token is already gone from this app.
  signOut(): void {
    const session = this.session();
    this.session.set(null);
    if (session) {
      this.http
        .post('/api/auth/logout', { refreshToken: session.refreshToken })
        .subscribe({ error: () => undefined });
    }
  }

  // The API rejected the access token (401): expired or invalid.
  clearSession(): void {
    this.session.set(null);
  }
}
