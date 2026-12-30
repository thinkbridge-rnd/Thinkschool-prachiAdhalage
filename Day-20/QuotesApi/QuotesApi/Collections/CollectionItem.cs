
namespace QuotesApi.Collections;

public sealed record CollectionItem(
    int QuoteId,
    DateTimeOffset AddedAt
);
