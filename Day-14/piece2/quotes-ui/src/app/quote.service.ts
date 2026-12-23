import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { CreateQuoteRequest, Quote } from './quote.model';

@Injectable({ providedIn: 'root' })
export class QuoteService {
  private readonly http = inject(HttpClient);

  // Relative URL: in development the Angular dev server proxies /api to
  // http://localhost:5130 (proxy.conf.json), because QuotesApi has no CORS policy.
  private readonly baseUrl = '/api/quotes';

  // GET /api/quotes?page=&size= returns a plain array (no total count).
  // The API accepts page >= 1 and size 1..100.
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
  createQuote(request: CreateQuoteRequest): Observable<Quote> {
    return this.http.post<Quote>(this.baseUrl, request);
  }
}
