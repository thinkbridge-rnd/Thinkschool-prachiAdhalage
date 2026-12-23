import { TestBed } from '@angular/core/testing';
import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { authInterceptor } from './auth.interceptor';
import { AuthService } from './auth.service';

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
});
