namespace QuotesApi;

public record CreateQuoteRequest(
    string? Author,
    string? Text
);