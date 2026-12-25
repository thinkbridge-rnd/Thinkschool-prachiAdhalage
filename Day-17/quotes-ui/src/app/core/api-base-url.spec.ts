import { TestBed } from '@angular/core/testing';
import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { AuthService } from '../auth/auth.service';
import { authInterceptor } from '../auth/auth.interceptor';
import { QuoteService } from '../quote.service';
import { API_BASE_URL, isQuotesApiUrl } from './api-base-url';
import { environment } from '../../environments/environment';

const API = 'https://quotes-api-day17.example.azurecontainerapps.io';

describe('isQuotesApiUrl', () => {
  it('development (base ""): only relative /api/ URLs', () => {
    expect(isQuotesApiUrl('/api/quotes', '')).toBe(true);
    expect(isQuotesApiUrl('/apix/quotes', '')).toBe(false);
    expect(isQuotesApiUrl('//other.site/api/quotes', '')).toBe(false);
    expect(isQuotesApiUrl(`${API}/api/quotes`, '')).toBe(false);
  });

  it('production (absolute base): only that origin, not look-alikes or relative URLs', () => {
    expect(isQuotesApiUrl(`${API}/api/quotes`, API)).toBe(true);
    expect(isQuotesApiUrl(`${API}/api/auth/login`, API)).toBe(true);
    expect(isQuotesApiUrl(`${API}.evil.com/api/quotes`, API)).toBe(false);
    expect(isQuotesApiUrl('https://evil.example/api/quotes', API)).toBe(false);
    expect(isQuotesApiUrl(`${API}/health`, API)).toBe(false);
    expect(isQuotesApiUrl('/api/quotes', API)).toBe(false);
  });

  it('the development environment keeps the proxy (empty base URL)', () => {
    expect(environment.apiBaseUrl).toBe('');
  });
});

// The deployed setup: the API is on another origin, so every call is an
// absolute URL. The JWT must still reach it, and nothing else.
describe('with a production API_BASE_URL', () => {
  let httpMock: HttpTestingController;
  let auth: AuthService;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
        { provide: API_BASE_URL, useValue: API },
      ],
    });
    httpMock = TestBed.inject(HttpTestingController);
    auth = TestBed.inject(AuthService);
  });

  afterEach(() => httpMock.verify());

  function signIn(): void {
    auth.signIn('test@example.com', 'TestPassword123!').subscribe();
    httpMock
      .expectOne(`${API}/api/auth/login`)
      .flush({ access_token: 'jwt-abc', refresh_token: 'rt', expires_in: 900 });
  }

  it('signs in at <API>/api/auth/login', () => {
    signIn();
    expect(auth.isSignedIn()).toBe(true);
  });

  it('QuoteService calls <API>/api/quotes with the Bearer token', () => {
    signIn();
    const quotes = TestBed.inject(QuoteService);
    quotes.getQuotes(1, 10).subscribe();
    const list = httpMock.expectOne((r) => r.url === `${API}/api/quotes`);
    expect(list.request.params.get('page')).toBe('1');
    expect(list.request.headers.get('Authorization')).toBe('Bearer jwt-abc');
    list.flush([]);

    quotes.getQuoteById(3).subscribe();
    const detail = httpMock.expectOne(`${API}/api/quotes/3`);
    expect(detail.request.headers.get('Authorization')).toBe('Bearer jwt-abc');
    detail.flush({});
  });

  it('never sends the token to other origins or look-alike hosts', () => {
    signIn();
    const http = TestBed.inject(HttpClient);
    for (const url of ['https://evil.example/api/quotes', `${API}.evil.com/api/quotes`, '/api/quotes']) {
      http.get(url).subscribe();
      const req = httpMock.expectOne(url);
      expect(req.request.headers.has('Authorization')).toBe(false);
      req.flush({});
    }
  });

  it('signOut revokes the refresh token at <API>/api/auth/logout', () => {
    signIn();
    auth.signOut();
    httpMock.expectOne(`${API}/api/auth/logout`).flush(null);
  });
});
