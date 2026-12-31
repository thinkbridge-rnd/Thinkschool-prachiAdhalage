using MediatR;

namespace QuotesApi.Collections.Queries;

/// <summary>
/// Read path: everything the "collection details" screen shows, in one call.
/// Returns null when the collection does not exist.
/// </summary>
public sealed record GetCollectionDetailsQuery(
    int CollectionId) : IRequest<CollectionDetailsReadModel?>;
