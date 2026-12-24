// QuotesApi maps GET /api/quotes/{id:int}: a C# int (Int32). Anything that
// is not a positive Int32 can never be a quote id, and the API answers it
// with the same empty 404 as a missing quote, so it is rejected here
// without a request and shown as "not a valid quote id".
export const MAX_QUOTE_ID = 2_147_483_647;

// "5" -> 5. Null for "abc", "0", "-1", "1.5", "1e3", " 5", "05", "", and
// for numbers above MAX_QUOTE_ID.
export function parseQuoteId(raw: string | null): number | null {
  if (raw === null || !/^[1-9]\d{0,9}$/.test(raw)) {
    return null;
  }
  const id = Number(raw);
  return id <= MAX_QUOTE_ID ? id : null;
}
