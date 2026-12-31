using System.Data;
using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Auth;
using QuotesApi.Data;
using QuotesApi.Models;

namespace QuotesApi.Tests;

// Behaviors that differ between SQLite (production) and SQL Server.
[Collection(SqlServerFixture.CollectionName)]
public class SqlServerBehaviorTests
{
    [Theory]
    [InlineData("TEST@EXAMPLE.COM")]
    [InlineData("Test@Example.com")]
    public async Task Login_WithDifferentEmailCasing_Succeeds_BecauseSqlServerCollationIsCaseInsensitive(
        string email)
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(email, "TestPassword123!"));

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
        var collation = await db.Database
            .SqlQueryRaw<string>("SELECT CAST(DATABASEPROPERTYEX(DB_NAME(), 'Collation') AS nvarchar(128)) AS Value")
            .SingleAsync();
        collation.Should().Contain("_CI_");
    }

    [Fact]
    public async Task DateTimeColumns_RoundTripFullTickPrecision()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();
        var expiresAt = new DateTime(2030, 1, 2, 3, 4, 5, DateTimeKind.Utc).AddTicks(1234567);
        var addedAt = new DateTimeOffset(2030, 1, 2, 3, 4, 5, TimeSpan.Zero).AddTicks(7654321);
        int collectionId;

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
            var user = await db.Users.SingleAsync();
            var token = new RefreshToken(user.Id, "precision-hash", expiresAt, Guid.NewGuid());
            token.Revoke(new DateTimeOffset(expiresAt));
            db.RefreshTokens.Add(token);

            var collection = await IntegrationTestData.AddCollectionAsync(db);
            collection.AddItem(7, addedAt);
            await db.SaveChangesAsync();
            collectionId = collection.Id;
        }

        using var verificationScope = factory.Services.CreateScope();
        var verificationDb = verificationScope.ServiceProvider.GetRequiredService<QuotesDbContext>();
        var stored = await verificationDb.RefreshTokens.AsNoTracking().SingleAsync();
        var item = (await verificationDb.Collections
            .AsNoTracking()
            .Include(c => c.Items)
            .SingleAsync(c => c.Id == collectionId)).Items.Single();

        stored.ExpiresAt.Ticks.Should().Be(expiresAt.Ticks);
        stored.RevokedAt!.Value.Ticks.Should().Be(expiresAt.Ticks);
        item.AddedAt.Should().Be(addedAt);
        item.AddedAt.Ticks.Should().Be(addedAt.Ticks);
    }

    [Fact]
    public async Task Transactions_UseReadCommitted_AndRolledBackWritesAreInvisible()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();
        using var scopeA = factory.Services.CreateScope();
        using var scopeB = factory.Services.CreateScope();
        var dbA = scopeA.ServiceProvider.GetRequiredService<QuotesDbContext>();
        var dbB = scopeB.ServiceProvider.GetRequiredService<QuotesDbContext>();

        await using var transaction = await dbA.Database.BeginTransactionAsync();
        var level = await dbA.Database
            .SqlQueryRaw<short>("SELECT transaction_isolation_level AS Value FROM sys.dm_exec_sessions WHERE session_id = @@SPID")
            .SingleAsync();
        level.Should().Be(2); // READ COMMITTED, the level RefreshTokenService.RotateAsync runs under.

        var quote = Quote.Create("Author", "Uncommitted", "owner",
            new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero)).Value!;
        dbA.Quotes.Add(quote);
        await dbA.SaveChangesAsync();

        // A READ UNCOMMITTED reader sees the pending row; after rollback no reader does.
        await using (var reader = await dbB.Database.BeginTransactionAsync(IsolationLevel.ReadUncommitted))
        {
            (await dbB.Quotes.AsNoTracking().AnyAsync(q => q.Id == quote.Id)).Should().BeTrue();
        }

        await transaction.RollbackAsync();

        (await dbB.Quotes.AsNoTracking().AnyAsync(q => q.Id == quote.Id)).Should().BeFalse();
    }
}
