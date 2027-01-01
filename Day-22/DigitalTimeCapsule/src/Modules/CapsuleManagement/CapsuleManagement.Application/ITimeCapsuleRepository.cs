using CapsuleManagement.Domain;

namespace CapsuleManagement.Application;

/// <summary>Persistence port for the TimeCapsule aggregate; implemented in Infrastructure.</summary>
public interface ITimeCapsuleRepository
{
    Task<TimeCapsule?> GetAsync(CapsuleId id, CancellationToken cancellationToken);

    Task AddAsync(TimeCapsule capsule, CancellationToken cancellationToken);

    /// <summary>Scheduled capsules whose unlock date has passed (used by the unlock worker).</summary>
    Task<IReadOnlyList<TimeCapsule>> GetDueForUnlockAsync(
        DateTimeOffset now, int batchSize, CancellationToken cancellationToken);

    /// <summary>Saves the aggregate and its domain events (as outbox rows) in one transaction.</summary>
    Task SaveChangesAsync(CancellationToken cancellationToken);
}
