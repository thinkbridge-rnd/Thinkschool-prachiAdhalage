using MediatR;
using QuotesApi.Common;

namespace QuotesApi.Collections.Commands;

public sealed class DeleteCollectionHandler
    : IRequestHandler<DeleteCollectionCommand, CommandResult>
{
    private readonly ICollectionRepository _collections;

    public DeleteCollectionHandler(ICollectionRepository collections)
    {
        _collections = collections;
    }

    public async Task<CommandResult> Handle(
        DeleteCollectionCommand command,
        CancellationToken cancellationToken)
    {
        var collection = await _collections.GetByIdAsync(
            command.CollectionId, cancellationToken);

        if (collection is null)
            return CollectionErrors.CollectionNotFound(command.CollectionId);

        await _collections.DeleteAsync(collection, cancellationToken);

        return CommandResult.Ok();
    }
}
