using MediatR;
using QuotesApi.Common;

namespace QuotesApi.Collections.Commands;

/// <summary>
/// Write path: add an existing quote to a collection.
/// </summary>
public sealed record AddQuoteToCollectionCommand(
    int CollectionId,
    int QuoteId) : IRequest<CommandResult>;
