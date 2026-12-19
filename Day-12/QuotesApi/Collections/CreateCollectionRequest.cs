namespace QuotesApi.Collections;

public sealed record CreateCollectionRequest(
    string Name,
    int OwnerId
);