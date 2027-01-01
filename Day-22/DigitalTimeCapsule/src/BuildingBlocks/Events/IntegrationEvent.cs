namespace BuildingBlocks.Events;

/// <summary>
/// An event one module publishes for other modules. It is stored in the
/// publishing module's outbox in the same transaction as the state change,
/// then dispatched in-process by a background worker.
/// </summary>
public abstract record IntegrationEvent
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public DateTimeOffset OccurredAt { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>Implemented by a module that reacts to another module's event.</summary>
public interface IIntegrationEventHandler<in TEvent>
    where TEvent : IntegrationEvent
{
    Task HandleAsync(TEvent integrationEvent, CancellationToken cancellationToken);
}
