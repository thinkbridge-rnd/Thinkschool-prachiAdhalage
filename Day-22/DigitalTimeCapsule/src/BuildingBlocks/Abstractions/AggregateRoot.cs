namespace BuildingBlocks.Abstractions;

/// <summary>
/// Base class for aggregate roots. Collects domain events raised by business
/// methods; Infrastructure reads them when saving (and writes them to the outbox).
/// </summary>
public abstract class AggregateRoot
{
    private readonly List<IDomainEvent> _domainEvents = [];

    public IReadOnlyList<IDomainEvent> DomainEvents => _domainEvents;

    protected void Raise(IDomainEvent domainEvent) => _domainEvents.Add(domainEvent);

    public void ClearDomainEvents() => _domainEvents.Clear();
}
