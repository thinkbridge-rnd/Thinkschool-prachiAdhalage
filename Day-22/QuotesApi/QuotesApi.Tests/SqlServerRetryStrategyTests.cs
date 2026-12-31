using FluentAssertions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using QuotesApi.Auth;
using QuotesApi.Configuration;
using QuotesApi.Data;
using QuotesApi.Models;

namespace QuotesApi.Tests;

// Day 17: in Azure the app uses UseQuotesSqlServer, which turns on EF's
// retrying execution strategy (Azure SQL serverless resumes from auto-pause).
// That strategy rejects user-started transactions unless they run inside the
// strategy, and refresh-token rotation opens one. This test runs the real
// rotation against SQL Server with the production options.
[Collection("SqlServer")]
public class SqlServerRetryStrategyTests
{
    [Fact]
    public async Task RefreshTokenRotation_WithProductionSqlServerOptions_Succeeds()
    {
        var connectionString = new SqlConnectionStringBuilder(SqlServerFixture.SharedConnectionString)
        {
            InitialCatalog = $"quotes_retry_{Guid.NewGuid():N}"
        }.ConnectionString;
        var builder = new DbContextOptionsBuilder<QuotesDbContext>();
        builder.UseQuotesSqlServer(connectionString, typeof(SqlServerRetryStrategyTests).Assembly.GetName().Name);
        var options = builder.Options;

        await using var db = new QuotesDbContext(options);
        await db.Database.MigrateAsync();
        try
        {
            var user = new User("retry@example.com", "not-a-real-hash");
            db.Users.Add(user);
            await db.SaveChangesAsync();

            var service = new RefreshTokenService(
                db,
                Options.Create(new JwtOptions { RefreshTokenLifetime = TimeSpan.FromDays(7) }),
                NullLogger<RefreshTokenService>.Instance,
                new FakeClock { UtcNow = DateTimeOffset.UtcNow });

            var first = await service.CreateAsync(user, CancellationToken.None);
            var (rotatedUser, second) = await service.RotateAsync(first, CancellationToken.None);

            rotatedUser!.Email.Should().Be("retry@example.com");
            second.Should().NotBeNullOrEmpty().And.NotBe(first);

            // The old token is now revoked: using it again is reuse.
            var (reusedUser, _) = await service.RotateAsync(first, CancellationToken.None);
            reusedUser.Should().BeNull();
        }
        finally
        {
            await db.Database.EnsureDeletedAsync();
        }
    }
}
