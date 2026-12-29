using MediatR;
using QuotesApi.Common;

namespace QuotesApi.Collections.Commands;

public sealed class AddQuoteToCollectionHandler
    : IRequestHandler<AddQuoteToCollectionCommand, CommandResult>
{
    private readonly ICollectionRepository _collections;
    private readonly IQuoteRepository _quotes;
    private readonly IClock _clock;

    public AddQuoteToCollectionHandler(
        ICollectionRepository collections,
        IQuoteRepository quotes,
        IClock clock)
    {
        _collections = collections;
        _quotes = quotes;
        _clock = clock;
    }

    public async Task<CommandResult> Handle(
        AddQuoteToCollectionCommand command,
        CancellationToken cancellationToken)
    {
        // Load the whole aggregate (tracked): the rules below need every item.
        var collection = await _collections.GetByIdAsync(
            command.CollectionId, cancellationToken);

        if (collection is null)
            return CollectionErrors.CollectionNotFound(command.CollectionId);

        // Soft-deleted quotes are hidden by the query filter, so they count as missing.
        var quote = await _quotes.GetByIdAsync(
            command.QuoteId, cancellationToken);

        if (quote is null)
            return CollectionErrors.QuoteNotFound(command.QuoteId);

        try
        {
            // All mutation goes through the aggregate root:
            // max 50 items, no duplicates, positive quote id.
            collection.AddItem(command.QuoteId, _clock.UtcNow);
        }
        catch (CollectionDomainException ex)
        {
            return CommandResult.Invalid(
                CollectionErrors.RuleViolatedTitle, ex.Message);
        }

        await _collections.UpdateAsync(collection, cancellationToken);

        return CommandResult.Ok();
    }
}
