import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { API_BASE_URL } from './core/api-base-url';
import { CreateQuoteRequest, Quote } from './quote.model';

// All QuotesApi quote calls live here; components never use HttpClient.
// Errors reach subscribers as ApiError (core/http/error.interceptor.ts).
// Contract verified by Day-15/CHARACTERIZATION-TEST-RESULTS.md.
@Injectable({ providedIn: 'root' })
export class QuoteService {
  private readonly http = inject(HttpClient);

  // Day 17: "<API_BASE_URL>/api/quotes". In development the base is '' and the
  // dev server proxies /api to http://localhost:5130 (proxy.conf.json); in
  // production it is the HTTPS URL of the deployed API, which allows this
  // app's origin through CORS.
  private readonly baseUrl = `${inject(API_BASE_URL)}/api/quotes`;

  // GET /api/quotes?page=&size= returns a plain JSON array (no paging
  // envelope, no total count). The API accepts page >= 1 and size 1..100.
  // Retried on network/5xx errors by retryInterceptor (GET only).
  getQuotes(page: number, size: number): Observable<Quote[]> {
    const params = new HttpParams().set('page', page).set('size', size);
    return this.http.get<Quote[]>(this.baseUrl, { params });
  }

  // GET /api/quotes/{id} returns one quote, or 404 with no body when the id
  // does not exist or the quote is soft-deleted (global query filter).
  getQuoteById(id: number): Observable<Quote> {
    return this.http.get<Quote>(`${this.baseUrl}/${id}`);
  }

  // POST /api/quotes (policy can-edit-quotes): needs a Bearer token with
  // quotes.write, added by authInterceptor. 201 returns the created quote;
  // 400 is a ValidationProblem whose errors are keyed "author" / "text";
  // 401 (no or expired token) and 403 (no quotes.write) have no body.
  // Never retried automatically (it is not a GET).
  createQuote(request: CreateQuoteRequest): Observable<Quote> {
    return this.http.post<Quote>(this.baseUrl, request);
  }
}
