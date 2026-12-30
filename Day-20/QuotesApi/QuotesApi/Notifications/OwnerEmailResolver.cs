using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;

namespace QuotesApi.Notifications;

public interface IOwnerEmailResolver
{
    /// <summary>The address to notify for this quote owner, or null to skip.</summary>
    Task<string?> ResolveAsync(string ownerId, CancellationToken cancellationToken);
}

/// <summary>
/// Local login (POST /api/auth/login): the token's NameIdentifier is Users.Id,
/// so the owner's email is read from the Users table.
/// Entra tokens: ownerId is the Entra "sub" claim, which is not a Users.Id;
/// those owners get no email for now (a later step reads the token's email claim).
/// </summary>
public sealed class OwnerEmailResolver : IOwnerEmailResolver
{
    private readonly QuotesDbContext _db;

    public OwnerEmailResolver(QuotesDbContext db) => _db = db;

    public async Task<string?> ResolveAsync(string ownerId, CancellationToken cancellationToken)
    {
        if (!int.TryParse(ownerId, out var userId))
            return null;

        var email = await _db.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => u.Email)
            .SingleOrDefaultAsync(cancellationToken);

        return string.IsNullOrWhiteSpace(email) ? null : email;
    }
}
