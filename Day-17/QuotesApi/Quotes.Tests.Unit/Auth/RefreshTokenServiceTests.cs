using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using QuotesApi.Configuration;
using Microsoft.Extensions.Logging;
using NSubstitute;
using QuotesApi.Auth;
using QuotesApi.Common;
using QuotesApi.Data;
using QuotesApi.Models;

namespace Quotes.Tests.Unit.Auth;

public class RefreshTokenServiceTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task CreateAsync_WithUser_PersistsHashedTokenAndFakeExpiry()
    {
        await using var database = await TestDatabase.CreateAsync();
        var clock = new FakeClock { UtcNow = Now };
        var user = await AddUserAsync(database.Context);
        var service = CreateService(database.Context, clock);

        var rawToken = await service.CreateAsync(user, CancellationToken.None);
        var storedToken = await database.Context.RefreshTokens.SingleAsync();

        rawToken.Should().NotBeNullOrWhiteSpace();
        storedToken.TokenHash.Should().NotBe(rawToken);
        storedToken.ExpiresAt.Should().Be(Now.AddDays(7).UtcDateTime);
        storedToken.UserId.Should().Be(user.Id);
        storedToken.FamilyId.Should().NotBeEmpty();
    }

    [Fact]
    public void ProductionConfiguration_RefreshTokenLifetime_IsSevenDays()
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: false)
            .Build();

        configuration.GetValue<TimeSpan>("Jwt:RefreshTokenLifetime").Should().Be(TimeSpan.FromDays(7));
    }

    [Fact]
    public async Task RotateAsync_WithActiveToken_CreatesReplacementInSameFamily()
    {
        await using var database = await TestDatabase.CreateAsync();
        var clock = new FakeClock { UtcNow = Now };
        var user = await AddUserAsync(database.Context);
        var service = CreateService(database.Context, clock);
        var originalRawToken = await service.CreateAsync(user, CancellationToken.None);
        var original = await database.Context.RefreshTokens.SingleAsync();

        var result = await service.RotateAsync(
            originalRawToken, CancellationToken.None);

        result.User.Should().NotBeNull();
        result.User!.Id.Should().Be(user.Id);
        result.RefreshToken.Should().NotBeNullOrWhiteSpace()
            .And.NotBe(originalRawToken);

        var tokens = await database.Context.RefreshTokens
            .OrderBy(token => token.Id)
            .ToListAsync();
        tokens.Should().HaveCount(2);
        tokens[0].IsRevoked.Should().BeTrue();
        tokens[0].ReplacedByToken.Should().Be(tokens[1].TokenHash);
        tokens[1].FamilyId.Should().Be(original.FamilyId);
        tokens[1].UserId.Should().Be(user.Id);
        tokens[1].ExpiresAt.Should().Be(Now.AddDays(7).UtcDateTime);
    }

    [Fact]
    public async Task RotateAsync_WithUnknownToken_ReturnsNoUserOrReplacement()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = CreateService(
            database.Context, new FakeClock { UtcNow = Now });

        var result = await service.RotateAsync("unknown-token", CancellationToken.None);

        result.User.Should().BeNull();
        result.RefreshToken.Should().BeNull();
        (await database.Context.RefreshTokens.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task RotateAsync_WithExpiredToken_RevokesAndReturnsNoUser()
    {
        await using var database = await TestDatabase.CreateAsync();
        var clock = new FakeClock { UtcNow = Now };
        var user = await AddUserAsync(database.Context);
        var rawToken = "expired-raw-token";
        var token = new RefreshToken(
            user.Id,
            HashToken(rawToken),
            Now.AddSeconds(-1).UtcDateTime,
            Guid.NewGuid());
        database.Context.RefreshTokens.Add(token);
        await database.Context.SaveChangesAsync();
        var service = CreateService(database.Context, clock);

        var result = await service.RotateAsync(rawToken, CancellationToken.None);

        result.User.Should().BeNull();
        result.RefreshToken.Should().BeNull();
        token.IsRevoked.Should().BeTrue();
        token.RevokedAt.Should().Be(Now.UtcDateTime);
    }

    [Fact]
    public async Task RotateAsync_WhenRotatedTokenIsReused_RevokesFamilyAndReplacement()
    {
        await using var database = await TestDatabase.CreateAsync();
        var clock = new FakeClock { UtcNow = Now };
        var user = await AddUserAsync(database.Context);
        var service = CreateService(database.Context, clock);
        var tokenA = await service.CreateAsync(user, CancellationToken.None);
        var tokenBResult = await service.RotateAsync(tokenA, CancellationToken.None);
        var tokenB = tokenBResult.RefreshToken!;

        var replayResult = await service.RotateAsync(tokenA, CancellationToken.None);
        var replacementResult = await service.RotateAsync(tokenB, CancellationToken.None);

        replayResult.User.Should().BeNull();
        replayResult.RefreshToken.Should().BeNull();
        replacementResult.User.Should().BeNull();
        replacementResult.RefreshToken.Should().BeNull();

        var family = await database.Context.RefreshTokens.ToListAsync();
        family.Should().HaveCount(2);
        family.Should().OnlyContain(token => token.IsRevoked);
        family.Select(token => token.FamilyId).Distinct().Should().ContainSingle();
    }

    [Fact]
    public async Task RotateAsync_WithAlreadyRevokedTokenWithoutReplacement_LeavesFamilyAlone()
    {
        await using var database = await TestDatabase.CreateAsync();
        var clock = new FakeClock { UtcNow = Now };
        var user = await AddUserAsync(database.Context);
        var familyId = Guid.NewGuid();
        var revokedRawToken = "revoked-token";
        var revokedToken = new RefreshToken(
            user.Id, HashToken(revokedRawToken), Now.AddDays(1).UtcDateTime, familyId);
        revokedToken.Revoke(Now);
        var activeSibling = new RefreshToken(
            user.Id, HashToken("active-sibling"), Now.AddDays(1).UtcDateTime, familyId);
        database.Context.RefreshTokens.AddRange(revokedToken, activeSibling);
        await database.Context.SaveChangesAsync();
        var service = CreateService(database.Context, clock);

        var result = await service.RotateAsync(
            revokedRawToken, CancellationToken.None);

        result.User.Should().BeNull();
        result.RefreshToken.Should().BeNull();
        activeSibling.IsRevoked.Should().BeFalse();
    }

    [Fact]
    public async Task RevokeAsync_WithValidToken_RevokesAndReturnsTrue()
    {
        await using var database = await TestDatabase.CreateAsync();
        var clock = new FakeClock { UtcNow = Now };
        var user = await AddUserAsync(database.Context);
        var service = CreateService(database.Context, clock);
        var rawToken = await service.CreateAsync(user, CancellationToken.None);

        var revoked = await service.RevokeAsync(rawToken, CancellationToken.None);

        revoked.Should().BeTrue();
        var token = await database.Context.RefreshTokens.SingleAsync();
        token.IsRevoked.Should().BeTrue();
        token.RevokedAt.Should().Be(Now.UtcDateTime);
    }

    [Fact]
    public async Task RevokeAsync_WithUnknownToken_ReturnsFalse()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = CreateService(
            database.Context, new FakeClock { UtcNow = Now });

        var revoked = await service.RevokeAsync("unknown-token", CancellationToken.None);

        revoked.Should().BeFalse();
    }

    [Fact]
    public async Task RevokeAsync_WithAlreadyRevokedToken_ReturnsFalse()
    {
        await using var database = await TestDatabase.CreateAsync();
        var clock = new FakeClock { UtcNow = Now };
        var user = await AddUserAsync(database.Context);
        var rawToken = "already-revoked-token";
        var token = new RefreshToken(
            user.Id,
            HashToken(rawToken),
            Now.AddDays(1).UtcDateTime,
            Guid.NewGuid());
        token.Revoke(clock.UtcNow);
        database.Context.RefreshTokens.Add(token);
        await database.Context.SaveChangesAsync();
        var service = CreateService(database.Context, clock);

        var revoked = await service.RevokeAsync(rawToken, CancellationToken.None);

        revoked.Should().BeFalse();
        token.RevokedAt.Should().Be(Now.UtcDateTime);
    }

    private static RefreshTokenService CreateService(
        QuotesDbContext context,
        IClock clock)
    {
        return new RefreshTokenService(
            context,
            JwtOptionsFor(),
            Substitute.For<ILogger<RefreshTokenService>>(),
            clock);
    }

    private static IOptions<JwtOptions> JwtOptionsFor() =>
        Options.Create(new JwtOptions
        {
            SigningKey = "01234567890123456789012345678901",
            Issuer = "quotes-tests",
            Audience = "quotes-tests-client",
            AccessTokenLifetime = TimeSpan.FromMinutes(15),
            RefreshTokenLifetime = TimeSpan.FromDays(7)
        });

    private static async Task<User> AddUserAsync(QuotesDbContext context)
    {
        var user = new User("user@example.com", "password-hash");
        context.Users.Add(user);
        await context.SaveChangesAsync();
        return user;
    }

    private static string HashToken(string token) =>
        Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private sealed class TestDatabase : IAsyncDisposable
    {
        private TestDatabase(
            SqliteConnection connection,
            QuotesDbContext context)
        {
            Connection = connection;
            Context = context;
        }

        public SqliteConnection Connection { get; }
        public QuotesDbContext Context { get; }

        public static async Task<TestDatabase> CreateAsync()
        {
            var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();
            var options = new DbContextOptionsBuilder<QuotesDbContext>()
                .UseSqlite(connection)
                .Options;
            var context = new QuotesDbContext(options);
            await context.Database.EnsureCreatedAsync();
            return new TestDatabase(connection, context);
        }

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            await Connection.DisposeAsync();
        }
    }
}
