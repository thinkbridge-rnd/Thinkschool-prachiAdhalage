namespace BuildingBlocks.Abstractions;

/// <summary>Something that happened inside one module's domain.</summary>
public interface IDomainEvent
{
    DateTimeOffset OccurredAt { get; }
}
