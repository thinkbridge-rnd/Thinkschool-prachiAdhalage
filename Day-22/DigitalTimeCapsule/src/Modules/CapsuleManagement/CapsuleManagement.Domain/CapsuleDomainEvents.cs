using BuildingBlocks.Abstractions;

namespace CapsuleManagement.Domain;

public sealed record CapsuleScheduled(CapsuleId CapsuleId, DateTimeOffset UnlockAt, DateTimeOffset OccurredAt)
    : IDomainEvent;

public sealed record CapsuleUnlocked(CapsuleId CapsuleId, DateTimeOffset OccurredAt)
    : IDomainEvent;
