
using System.Security.Cryptography;
using System.Text;
using System.Data;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuotesApi.Common;
using QuotesApi.Configuration;
using QuotesApi.Data;
using QuotesApi.Diagnostics;
using QuotesApi.Models;

namespace QuotesApi.Auth;

public class RefreshTokenService
{
    private readonly QuotesDbContext _db;
    private readonly JwtOptions _options;
    private readonly ILogger<RefreshTokenService> _logger;
    private readonly IClock _clock;

    public RefreshTokenService(
        QuotesDbContext db,
        IOptions<JwtOptions> options,
        ILogger<RefreshTokenService> logger,
        IClock clock)
    {
        _db = db;
        _options = options.Value;
        _logger = logger;
        _clock = clock;
    }

    private static string GenerateRawToken()
    {
        return Convert.ToBase64String(
            RandomNumberGenerator.GetBytes(64));
    }

    private static string HashToken(string token)
    {
        return Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }

    public async Task<string> CreateAsync(
        User user,
        CancellationToken cancellationToken)
    {
        var rawToken = GenerateRawToken();
        var hash = HashToken(rawToken);

        var refreshToken = new RefreshToken(
            user.Id,
            hash,
            _clock.UtcNow.UtcDateTime.Add(_options.RefreshTokenLifetime),
            Guid.NewGuid());

        _db.RefreshTokens.Add(refreshToken);
        await _db.SaveChangesAsync(cancellationToken);

        return rawToken;
    }

    public async Task<(User? User, string? RefreshToken)> RotateAsync(
        string rawToken,
        CancellationToken cancellationToken)
    {
        // Custom span around the security-critical rotation (transaction, row
        // lock, reuse detection). Tagged with the outcome only - never the
        // raw token or its hash.
        using var activity = QuotesTelemetry.ActivitySource.StartActivity(
            QuotesTelemetry.Spans.RefreshTokenRotate);

        try
        {
            // Day 17: in Azure the SQL Server provider retries transient errors
            // (UseQuotesSqlServer). A retrying strategy refuses a transaction we
            // open ourselves, so the whole rotation (transaction included) runs
            // inside the strategy and is retried as one unit. Only before a
            // retry is the change tracker cleared, so the retry starts from what
            // the database holds (the failed attempt was rolled back); the first
            // attempt leaves already-tracked entities alone. With SQLite the
            // default strategy just runs it once.
            var strategy = _db.Database.CreateExecutionStrategy();
            var attempt = 0;
            return await strategy.ExecuteAsync(async () =>
            {
                if (attempt++ > 0)
                    _db.ChangeTracker.Clear();
                return await RotateCoreAsync(rawToken, activity, cancellationToken);
            });

        }
        catch (Exception ex)
        {
            QuotesTelemetry.RecordFailure(activity, ex);
            throw;
        }
    }

    private static void SetOutcome(Activity? activity, string outcome) =>    // recording the result in telemetry 
        activity?.SetTag(QuotesTelemetry.Tags.RefreshTokenOutcome, outcome);

    private async Task<(User? User, string? RefreshToken)> RotateCoreAsync(
        string rawToken,
        Activity? activity,
        CancellationToken cancellationToken)
    {
        await using var transaction =
            _db.Database.ProviderName == "Microsoft.EntityFrameworkCore.SqlServer"
            ? await _db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable,
                cancellationToken)
            : await _db.Database.BeginTransactionAsync(cancellationToken);
        var now = _clock.UtcNow;

        var hash = HashToken(rawToken);

        IQueryable<RefreshToken> refreshTokens = _db.RefreshTokens;
        if (_db.Database.ProviderName == "Microsoft.EntityFrameworkCore.SqlServer")
        {
            refreshTokens = _db.RefreshTokens.FromSqlRaw<RefreshToken>(
                "SELECT * FROM [RefreshTokens] WITH (UPDLOCK, HOLDLOCK) " +
                "WHERE [TokenHash] = {0}",
                hash);
        }

        var oldToken = await refreshTokens
            .Include(x => x.User)
            .FirstOrDefaultAsync(cancellationToken);

        if (oldToken is null)
{
    _logger.LogWarning("Refresh token lookup failed: token not found.");
    await transaction.RollbackAsync(cancellationToken);
    SetOutcome(activity, "not_found");
    return (null, null);
}

_logger.LogInformation(
    "Refresh token found. Revoked: {Revoked}, Expired: {Expired}",
    oldToken.IsRevoked,
    oldToken.IsExpiredAt(now));

        if (oldToken.IsRevoked)
        {
            if (oldToken.ReplacedByToken is not null)
            {
                var family = await _db.RefreshTokens
                    .Where(x => x.FamilyId == oldToken.FamilyId)
                    .ToListAsync(cancellationToken);

                foreach (var token in family)
                    token.Revoke(now);

                _logger.LogWarning(
                    "Refresh token reuse detected for family {FamilyId}",
                    oldToken.FamilyId);

                await _db.SaveChangesAsync(cancellationToken);
                SetOutcome(activity, "reuse_detected");
            }
            else
            {
                SetOutcome(activity, "revoked");
            }

            await transaction.CommitAsync(cancellationToken);
            return (null, null);
        }

        if (oldToken.IsExpiredAt(now))
        {
            oldToken.Revoke(now);
            await _db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            SetOutcome(activity, "expired");
            return (null, null);
        }

        var newRawToken = GenerateRawToken();
        var newHash = HashToken(newRawToken);

        var newToken = new RefreshToken(
            oldToken.UserId,
            newHash,
            now.UtcDateTime.Add(_options.RefreshTokenLifetime),
            oldToken.FamilyId);

        oldToken.Revoke(now, newHash);

        _db.RefreshTokens.Add(newToken);
        await _db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        SetOutcome(activity, "rotated");
        return (oldToken.User, newRawToken);
    }

    public async Task<bool> RevokeAsync(
        string rawToken,
        CancellationToken cancellationToken)
    {
        var hash = HashToken(rawToken);

        var token = await _db.RefreshTokens
            .FirstOrDefaultAsync(
                x => x.TokenHash == hash,
                cancellationToken);

        if (token is null || token.IsRevoked)
            return false;

        token.Revoke(_clock.UtcNow);

        await _db.SaveChangesAsync(cancellationToken);
        return true;
    }
}
