namespace BuildingBlocks.Abstractions;

/// <summary>
/// The signed-in user, as other modules see it. Implemented by the Identity
/// module, so CapsuleManagement gets the owner id without referencing Identity.
/// </summary>
public interface ICurrentUser
{
    bool IsAuthenticated { get; }

    Guid UserId { get; }
}
