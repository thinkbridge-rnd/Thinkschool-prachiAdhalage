// Mirrors the JSON that QuotesApi (Day-12/piece2) returns for its Quote entity.
// ASP.NET Core serializes the entity's properties in camelCase.
export interface Quote {
  id: number;
  ownerId: string;
  author: string;
  text: string;
  isDeleted: boolean;
  createdAt: string | null; // UTC ISO string; null for quotes created before the column existed
}


// Body of POST /api/quotes: QuotesApi CreateQuoteRequest(string? Author, string? Text).
// Exactly these two fields. The API sets id, ownerId (from the token),
// createdAt (from IClock) and isDeleted itself.
export interface CreateQuoteRequest {
  author: string;
  text: string;
}
