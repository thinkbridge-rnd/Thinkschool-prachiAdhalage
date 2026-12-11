
namespace QuotesApi.Models;

public class RefreshToken
{
    public int Id { get; private set; }
    public int UserId { get; private set; }
    public string TokenHash { get; private set; } = string.Empty;
    public DateTime ExpiresAt { get; private set; }
    public DateTime? RevokedAt { get; private set; }
    public string? ReplacedByToken { get; private set; }
    public Guid FamilyId { get; private set; }

    public User User { get; private set; } = null!;

    private RefreshToken() { }

    public RefreshToken(
        int userId,
        string tokenHash,
        DateTime expiresAt,
        Guid familyId)
    {
        UserId = userId;
        TokenHash = tokenHash;
        ExpiresAt = expiresAt;
        FamilyId = familyId;
    }

    public bool IsExpiredAt(DateTimeOffset utcNow) =>
        ExpiresAt <= utcNow.UtcDateTime;

    public bool IsRevoked => RevokedAt.HasValue;

    public void Revoke(
        DateTimeOffset utcNow,
        string? replacedByToken = null)
    {
        RevokedAt = utcNow.UtcDateTime;
        ReplacedByToken = replacedByToken;
    }
}
