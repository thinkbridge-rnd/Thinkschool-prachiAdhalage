using MediatR;
using QuotesApi.Common;

namespace QuotesApi.Collections.Commands;

/// <summary>
/// Write path: remove a quote from a collection.
/// </summary>
public sealed record RemoveQuoteFromCollectionCommand(
    int CollectionId,
    int QuoteId) : IRequest<CommandResult>;
