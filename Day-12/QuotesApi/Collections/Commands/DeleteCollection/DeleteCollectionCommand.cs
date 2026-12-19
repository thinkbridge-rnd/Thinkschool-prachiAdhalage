using MediatR;
using QuotesApi.Common;

namespace QuotesApi.Collections.Commands;

/// <summary>
/// Write path: delete a collection (its items are removed by the cascade).
/// </summary>
public sealed record DeleteCollectionCommand(
    int CollectionId) : IRequest<CommandResult>;
