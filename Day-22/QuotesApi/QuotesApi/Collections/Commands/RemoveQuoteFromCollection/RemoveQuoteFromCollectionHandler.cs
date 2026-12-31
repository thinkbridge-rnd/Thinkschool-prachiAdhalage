using MediatR;
using QuotesApi.Common;

namespace QuotesApi.Collections.Commands;

public sealed class RemoveQuoteFromCollectionHandler
    : IRequestHandler<RemoveQuoteFromCollectionCommand, CommandResult>
{
    private readonly ICollectionRepository _collections;

    public RemoveQuoteFromCollectionHandler(ICollectionRepository collections)
    {
        _collections = collections;
    }

    public async Task<CommandResult> Handle(
        RemoveQuoteFromCollectionCommand command,
        CancellationToken cancellationToken)
    {
        var collection = await _collections.GetByIdAsync(
            command.CollectionId, cancellationToken);

        if (collection is null)
            return CollectionErrors.CollectionNotFound(command.CollectionId);

        try
        {
            collection.RemoveItem(command.QuoteId);
        }
        catch (CollectionItemNotFoundException ex)
        {
            return CommandResult.NotFound(
                CollectionErrors.QuoteNotInCollectionTitle, ex.Message);
        }

        await _collections.UpdateAsync(collection, cancellationToken);

        return CommandResult.Ok();
    }
}
