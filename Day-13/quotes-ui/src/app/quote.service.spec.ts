import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { QuoteService } from './quote.service';
import { Quote } from './quote.model';

describe('QuoteService', () => {
  let service: QuoteService;
  let httpMock: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting()],
    });
    service = TestBed.inject(QuoteService);
    httpMock = TestBed.inject(HttpTestingController);
  });

  afterEach(() => httpMock.verify());

  it('GETs /api/quotes with page and size query parameters', () => {
    const response: Quote[] = [
      { id: 3, ownerId: '1', author: 'A', text: 'T', isDeleted: false, createdAt: null },
    ];
    let received: Quote[] | undefined;

    service.getQuotes(2, 25).subscribe((quotes) => (received = quotes));

    const req = httpMock.expectOne('/api/quotes?page=2&size=25');
    expect(req.request.method).toBe('GET');
    req.flush(response);

    expect(received).toEqual(response);
  });

  it('GETs /api/quotes/{id} for one quote', () => {
    const response: Quote = {
      id: 300002, ownerId: '1', author: 'Ada Achebe', text: 'Patience is the beginning of wisdom. #0',
      isDeleted: false, createdAt: '2026-12-18T08:36:49.1738419Z',
    };
    let received: Quote | undefined;

    service.getQuoteById(300002).subscribe((quote) => (received = quote));

    const req = httpMock.expectOne('/api/quotes/300002');
    expect(req.request.method).toBe('GET');
    req.flush(response);

    expect(received).toEqual(response);
  });
});
