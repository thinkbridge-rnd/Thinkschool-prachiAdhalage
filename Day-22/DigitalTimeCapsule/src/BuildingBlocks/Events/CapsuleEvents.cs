namespace BuildingBlocks.Events;

/// <summary>Published by CapsuleManagement when a capsule is scheduled.</summary>
public sealed record CapsuleScheduledIntegrationEvent(
    Guid CapsuleId,
    Guid OwnerId,
    DateTimeOffset UnlockAt) : IntegrationEvent;

/// <summary>
/// Published by CapsuleManagement when a capsule unlocks. DeliveryNotifications
/// emails the recipients. The event Id is the idempotency key: one email per
/// (event Id, recipient), however many times the event is delivered.
/// </summary>
public sealed record CapsuleUnlockedIntegrationEvent(
    Guid CapsuleId,
    string Title,
    IReadOnlyList<string> RecipientEmails,
    DateTimeOffset UnlockedAt) : IntegrationEvent;
