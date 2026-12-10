
using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;
using QuotesApi.Models;

namespace QuotesApi.Auth;

public class AuthService
{
    private readonly QuotesDbContext _db;

    public AuthService(QuotesDbContext db)
    {
        _db = db;
    }

    public async Task<User?> AuthenticateAsync(
        string email,
        string password,
        CancellationToken cancellationToken)
    {
        var user = await _db.Users
            .FirstOrDefaultAsync(
                u => u.Email == email,
                cancellationToken);

        if (user is null)
            return null;

        var isValid = BCrypt.Net.BCrypt.Verify(
            password,
            user.PasswordHash);

        return isValid ? user : null;
    }
}
