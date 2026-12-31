using MediatR;
using QuotesApi.Common;

namespace QuotesApi.Collections.Commands;

/// <summary>
/// Write path: create a new, empty collection. Returns the new collection id.
/// </summary>
public sealed record CreateCollectionCommand(
    string Name,
    int OwnerId) : IRequest<CommandResult<int>>;
