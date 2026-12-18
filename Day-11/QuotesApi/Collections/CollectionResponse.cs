namespace QuotesApi.Collections;

public sealed record CollectionItemResponse(
    int QuoteId,
    DateTimeOffset AddedAt
);

public sealed record CollectionResponse(
    int Id,
    string Name,
    int OwnerId,
    IReadOnlyList<CollectionItemResponse> Items
)
{
    public static CollectionResponse From(Collection collection) =>
        new(
            collection.Id,
            collection.Name,
            collection.OwnerId,
            collection.Items
                .Select(item => new CollectionItemResponse(item.QuoteId, item.AddedAt))
                .ToList());
}
