import { TestBed } from '@angular/core/testing';
import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { authInterceptor } from './auth.interceptor';
import { AuthService, SESSION_STORAGE_KEY } from './auth.service';

describe('AuthService + authInterceptor', () => {
  let auth: AuthService;
  let http: HttpClient;
  let httpMock: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
      ],
    });
    auth = TestBed.inject(AuthService);
    http = TestBed.inject(HttpClient);
    httpMock = TestBed.inject(HttpTestingController);
  });

  afterEach(() => httpMock.verify());

  function signIn(): void {
    auth.signIn('test@example.com', 'TestPassword123!').subscribe();
    httpMock
      .expectOne('/api/auth/login')
      .flush({ access_token: 'access-1', refresh_token: 'refresh-1', expires_in: 900 });
  }

  it('POSTs { email, password } to /api/auth/login and keeps the session', () => {
    auth.signIn('test@example.com', 'TestPassword123!').subscribe();
    const req = httpMock.expectOne('/api/auth/login');
    expect(req.request.method).toBe('POST');
    expect(req.request.body).toEqual({ email: 'test@example.com', password: 'TestPassword123!' });
    req.flush({ access_token: 'access-1', refresh_token: 'refresh-1', expires_in: 900 });

    expect(auth.isSignedIn()).toBe(true);
    expect(auth.email()).toBe('test@example.com');
    expect(auth.accessToken()).toBe('access-1');
  });

  it('stays signed out when login fails', () => {
    auth.signIn('test@example.com', 'wrong').subscribe({ error: () => undefined });
    httpMock.expectOne('/api/auth/login').flush(null, { status: 401, statusText: 'Unauthorized' });
    expect(auth.isSignedIn()).toBe(false);
  });

  it('sends no Authorization header while signed out', () => {
    http.post('/api/quotes', {}).subscribe();
    const req = httpMock.expectOne('/api/quotes');
    expect(req.request.headers.has('Authorization')).toBe(false);
    req.flush({});
  });

  it('adds the Bearer token to /api/ requests once signed in', () => {
    signIn();
    http.post('/api/quotes', {}).subscribe();
    const req = httpMock.expectOne('/api/quotes');
    expect(req.request.headers.get('Authorization')).toBe('Bearer access-1');
    req.flush({});
  });

  it('never sends the token to another origin', () => {
    signIn();
    http.get('https://dummyjson.com/quotes/random').subscribe();
    const req = httpMock.expectOne('https://dummyjson.com/quotes/random');
    expect(req.request.headers.has('Authorization')).toBe(false);
    req.flush({});
  });

  // Day 15 rules for the auth interceptor.
  it('does not overwrite an Authorization header the caller already set', () => {
    signIn();
    http.get('/api/quotes', { headers: { Authorization: 'Bearer caller-token' } }).subscribe();
    const req = httpMock.expectOne('/api/quotes');
    expect(req.request.headers.getAll('Authorization')).toEqual(['Bearer caller-token']);
    req.flush([]);
  });

  it('does not add an empty or blank token', () => {
    auth.signIn('test@example.com', 'TestPassword123!').subscribe();
    httpMock
      .expectOne('/api/auth/login')
      .flush({ access_token: '   ', refresh_token: 'refresh-1', expires_in: 900 });

    http.get('/api/quotes').subscribe();
    const req = httpMock.expectOne('/api/quotes');
    expect(req.request.headers.has('Authorization')).toBe(false);
    req.flush([]);
  });

  it('does not send the token to absolute or protocol-relative URLs that contain /api/', () => {
    signIn();
    http.get('https://evil.example/api/quotes').subscribe();
    http.get('//evil.example/api/quotes').subscribe();
    for (const url of ['https://evil.example/api/quotes', '//evil.example/api/quotes']) {
      const req = httpMock.expectOne(url);
      expect(req.request.headers.has('Authorization')).toBe(false);
      req.flush([]);
    }
  });

  it('signOut forgets the session and revokes the refresh token', () => {
    signIn();
    auth.signOut();

    expect(auth.isSignedIn()).toBe(false);
    const req = httpMock.expectOne('/api/auth/logout');
    expect(req.request.body).toEqual({ refreshToken: 'refresh-1' });
    expect(req.request.headers.has('Authorization')).toBe(false); // already signed out
    req.flush({ message: 'Logged out successfully.' });
  });

  it('clearSession forgets the session without calling the API', () => {
    signIn();
    auth.clearSession();
    expect(auth.isSignedIn()).toBe(false);
    httpMock.expectNone('/api/auth/logout');
  });

  // ---- Day 16: the session survives a reload (sessionStorage) ----

  const stored = () => JSON.parse(sessionStorage.getItem(SESSION_STORAGE_KEY) ?? 'null');

  // A new AuthService reading sessionStorage, as after a page reload.
  function reloadedAuthService(): AuthService {
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      providers: [provideHttpClient(withInterceptors([authInterceptor])), provideHttpClientTesting()],
    });
    httpMock = TestBed.inject(HttpTestingController);
    return TestBed.inject(AuthService);
  }

  it('stores email, access token and expiry after sign-in, but never the refresh token', () => {
    const before = Date.now();
    signIn();
    const saved = stored();
    expect(saved.email).toBe('test@example.com');
    expect(saved.accessToken).toBe('access-1');
    expect(saved.expiresAt).toBeGreaterThanOrEqual(before + 900_000);
    expect(JSON.stringify(saved)).not.toContain('refresh-1');
  });

  it('a reloaded app is still signed in and sends the same Bearer token', () => {
    signIn();
    const reloaded = reloadedAuthService();
    expect(reloaded.isSignedIn()).toBe(true);
    expect(reloaded.email()).toBe('test@example.com');

    TestBed.inject(HttpClient).get('/api/quotes/1').subscribe();
    expect(httpMock.expectOne('/api/quotes/1').request.headers.get('Authorization')).toBe('Bearer access-1');
  });

  it('signOut and clearSession remove the stored session', () => {
    signIn();
    auth.clearSession();
    expect(sessionStorage.getItem(SESSION_STORAGE_KEY)).toBeNull();

    signIn();
    auth.signOut();
    httpMock.expectOne('/api/auth/logout').flush({});
    expect(sessionStorage.getItem(SESSION_STORAGE_KEY)).toBeNull();
  });

  it('after a reload, signOut forgets the session without a logout call (no refresh token to revoke)', () => {
    signIn();
    const reloaded = reloadedAuthService();
    reloaded.signOut();
    expect(reloaded.isSignedIn()).toBe(false);
    httpMock.expectNone('/api/auth/logout');
  });

  it.each([
    ['expired', JSON.stringify({ email: 'a@b.c', accessToken: 'jwt', expiresAt: 1 })],
    ['not JSON', '{oops'],
    ['missing token', JSON.stringify({ email: 'a@b.c', expiresAt: Date.now() + 60_000 })],
    ['blank token', JSON.stringify({ email: 'a@b.c', accessToken: '  ', expiresAt: Date.now() + 60_000 })],
    ['expiry not a number', JSON.stringify({ email: 'a@b.c', accessToken: 'jwt', expiresAt: 'later' })],
  ])('a stored session that is %s is not restored', (_label, raw) => {
    sessionStorage.setItem(SESSION_STORAGE_KEY, raw);
    const reloaded = reloadedAuthService();
    expect(reloaded.isSignedIn()).toBe(false);
    expect(reloaded.accessToken()).toBeNull();
  });

  it('hasValidSession is false, and clears the session, once expiresAt has passed', () => {
    signIn();
    expect(auth.hasValidSession()).toBe(true);
    const clock = vi.spyOn(Date, 'now').mockReturnValue(Date.now() + 900_000);
    try {
      expect(auth.hasValidSession()).toBe(false);
      expect(auth.isSignedIn()).toBe(false);
      expect(sessionStorage.getItem(SESSION_STORAGE_KEY)).toBeNull();
    } finally {
      clock.mockRestore();
    }
  });

  it('still signs in when sessionStorage throws (storage blocked)', () => {
    const setItem = vi.spyOn(Storage.prototype, 'setItem').mockImplementation(() => {
      throw new DOMException('blocked', 'SecurityError');
    });
    try {
      signIn();
      expect(auth.isSignedIn()).toBe(true);
    } finally {
      setItem.mockRestore();
    }
  });
});
