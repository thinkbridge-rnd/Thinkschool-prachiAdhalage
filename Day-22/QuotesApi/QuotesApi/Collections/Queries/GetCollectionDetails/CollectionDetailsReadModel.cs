namespace QuotesApi.Collections.Queries;

/// <summary>
/// Read model for the collection details screen. Denormalized: each item
/// already carries the quote's author and text, which the write model
/// (Collection / CollectionItem) never stores; it only keeps QuoteId.
/// Not an EF entity: no DbSet, no table, no migration.
/// </summary>
public sealed record CollectionDetailsReadModel(
    int Id,
    string Name,
    int OwnerId,
    int ItemCount,
    IReadOnlyList<CollectionQuoteReadModel> Items);

/// <summary>
/// One row of the collection screen: the quote joined in from the Quotes table.
/// </summary>
public sealed record CollectionQuoteReadModel(
    int QuoteId,
    string Author,
    string Text,
    DateTimeOffset AddedAt);
