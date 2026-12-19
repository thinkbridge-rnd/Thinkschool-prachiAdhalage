using MediatR;
using QuotesApi.Common;

namespace QuotesApi.Collections.Commands;

public sealed class CreateCollectionHandler
    : IRequestHandler<CreateCollectionCommand, CommandResult<int>>
{
    private readonly ICollectionRepository _repository;

    public CreateCollectionHandler(ICollectionRepository repository)
    {
        _repository = repository;
    }

    public async Task<CommandResult<int>> Handle(
        CreateCollectionCommand command,
        CancellationToken cancellationToken)
    {
        try
        {
            // The aggregate constructor enforces the rules (name 3-80, owner > 0).
            var collection = new Collection(command.Name, command.OwnerId);

            await _repository.AddAsync(collection, cancellationToken);

            return CommandResult<int>.Ok(collection.Id);
        }
        catch (CollectionDomainException ex)
        {
            return CommandResult<int>.Invalid(
                CollectionErrors.RuleViolatedTitle, ex.Message);
        }
    }
}
