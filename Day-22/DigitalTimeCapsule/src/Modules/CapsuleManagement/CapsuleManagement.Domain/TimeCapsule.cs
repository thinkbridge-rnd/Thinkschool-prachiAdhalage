using BuildingBlocks.Abstractions;

namespace CapsuleManagement.Domain;

/// <summary>
/// Aggregate root. All changes go through its methods, which enforce the rules:
/// - it always has an owner (OwnerId rejects an empty id);
/// - only the owner can modify it, and not after it has unlocked;
/// - the unlock date must be in the future when scheduling;
/// - its content cannot be accessed while it is scheduled (locked);
/// - it unlocks only once, so CapsuleUnlocked is raised only once.
/// </summary>
public sealed class TimeCapsule : AggregateRoot
{
    private readonly List<Recipient> _recipients = [];
    private readonly List<ContentReference> _contentReferences = [];

    private TimeCapsule(CapsuleId id, OwnerId ownerId, CapsuleTitle title, DateTimeOffset createdAt)
    {
        Id = id;
        OwnerId = ownerId;
        Title = title;
        CreatedAt = createdAt;
        Status = CapsuleStatus.Draft;
    }

    public CapsuleId Id { get; }
    public OwnerId OwnerId { get; }
    public CapsuleTitle Title { get; private set; }
    public DateTimeOffset? UnlockAt { get; private set; }
    public CapsuleStatus Status { get; private set; }
    public DateTimeOffset CreatedAt { get; }
    public IReadOnlyList<Recipient> Recipients => _recipients;
    public IReadOnlyList<ContentReference> ContentReferences => _contentReferences;

    public static TimeCapsule Create(OwnerId ownerId, CapsuleTitle title, DateTimeOffset now) =>
        new(CapsuleId.New(), ownerId, title, now);

    public void Rename(OwnerId requestedBy, CapsuleTitle title)
    {
        EnsureOwnerCanModify(requestedBy);
        Title = title;
    }

    public void AddRecipient(OwnerId requestedBy, Recipient recipient)
    {
        EnsureOwnerCanModify(requestedBy);
        if (!_recipients.Contains(recipient))
            _recipients.Add(recipient);
    }

    public void AddContent(OwnerId requestedBy, ContentReference content)
    {
        EnsureOwnerCanModify(requestedBy);
        if (!_contentReferences.Contains(content))
            _contentReferences.Add(content);
    }

    public void Schedule(OwnerId requestedBy, DateTimeOffset unlockAt, DateTimeOffset now)
    {
        EnsureOwnerCanModify(requestedBy);
        if (unlockAt <= now)
            throw new DomainException("The unlock date must be in the future.");

        UnlockAt = unlockAt;
        Status = CapsuleStatus.Scheduled;
        Raise(new CapsuleScheduled(Id, unlockAt, now));
    }

    /// <summary>
    /// Called by the unlock worker. Returns false if the capsule was already
    /// unlocked, so processing the same capsule twice raises no second event.
    /// </summary>
    public bool Unlock(DateTimeOffset now)
    {
        if (Status == CapsuleStatus.Unlocked)
            return false;
        if (Status != CapsuleStatus.Scheduled)
            throw new DomainException("Only a scheduled capsule can be unlocked.");
        if (now < UnlockAt)
            throw new DomainException("The capsule is not due to unlock yet.");

        Status = CapsuleStatus.Unlocked;
        Raise(new CapsuleUnlocked(Id, now));
        return true;
    }

    /// <summary>A scheduled capsule stays locked until the worker unlocks it.</summary>
    public void EnsureContentAccessible()
    {
        if (Status == CapsuleStatus.Scheduled)
            throw new DomainException("The capsule is locked until its unlock date.");
    }

    private void EnsureOwnerCanModify(OwnerId requestedBy)
    {
        if (requestedBy != OwnerId)
            throw new DomainException("Only the owner can modify this capsule.");
        if (Status == CapsuleStatus.Unlocked)
            throw new DomainException("An unlocked capsule can no longer be modified.");
    }
}
