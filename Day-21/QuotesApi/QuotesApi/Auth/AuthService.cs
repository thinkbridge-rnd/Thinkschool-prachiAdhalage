
using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;
using QuotesApi.Diagnostics;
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
        // Custom span: covers the user lookup and the deliberately slow BCrypt
        // check. Only a success/failure outcome is tagged - never the email,
        // and not *why* it failed, so traces cannot reveal which emails exist.
        using var activity = QuotesTelemetry.ActivitySource.StartActivity(   // creating span named authenticate
            QuotesTelemetry.Spans.AuthAuthenticate);

        try
        {
            var user = await _db.Users
                .FirstOrDefaultAsync(
                    u => u.Email == email,
                    cancellationToken);

            var isValid = user is not null && BCrypt.Net.BCrypt.Verify(
                password,
                user.PasswordHash);

            activity?.SetTag(
                QuotesTelemetry.Tags.AuthOutcome,
                isValid ? "success" : "failure");

            return isValid ? user : null;
        }
        catch (Exception ex)
        {
            QuotesTelemetry.RecordFailure(activity, ex);
            throw;
        }
    }
}
