using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuotesApi.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using QuotesApi.Auth;
using QuotesApi.Common;
using QuotesApi.Data;
using QuotesApi.Diagnostics;
using QuotesApi.Models;

namespace Quotes.Tests.Unit.Tracing;

public class CustomSpanTests : IDisposable
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

    private readonly SpanCollector _collector = new();

    public void Dispose() => _collector.Dispose();

    [Fact]
    public async Task AuthenticateAsync_WithCorrectCredentials_CreatesSuccessSpanUnderCurrentTrace()
    {
        await using var database = await TestDatabase.CreateAsync();
        database.Context.Users.Add(new User(
            "span-user@example.com", BCrypt.Net.BCrypt.HashPassword("Correct-Password1")));
        await database.Context.SaveChangesAsync();
        var service = new AuthService(database.Context);

        using var root = SpanCollector.StartRoot();
        var user = await service.AuthenticateAsync(
            "span-user@example.com", "Correct-Password1", CancellationToken.None);
        root.Stop();

        user.Should().NotBeNull();
        var span = _collector.SpansIn(root).Should().ContainSingle().Subject;
        span.OperationName.Should().Be(QuotesTelemetry.Spans.AuthAuthenticate);
        span.ParentSpanId.Should().Be(root.SpanId);
        span.GetTagItem(QuotesTelemetry.Tags.AuthOutcome).Should().Be("success");
        span.Status.Should().Be(ActivityStatusCode.Unset);
        AllTagValues(span).Should().NotContain(v =>
            v.Contains("span-user@example.com") || v.Contains("Correct-Password1"));
    }

    [Theory]
    [InlineData("span-user@example.com", "Wrong-Password1")]
    [InlineData("unknown@example.com", "Correct-Password1")]
    public async Task AuthenticateAsync_WithBadCredentials_TagsGenericFailure(
        string email, string password)
    {
        await using var database = await TestDatabase.CreateAsync();
        database.Context.Users.Add(new User(
            "span-user@example.com", BCrypt.Net.BCrypt.HashPassword("Correct-Password1")));
        await database.Context.SaveChangesAsync();
        var service = new AuthService(database.Context);

        using var root = SpanCollector.StartRoot();
        var user = await service.AuthenticateAsync(email, password, CancellationToken.None);
        root.Stop();

        user.Should().BeNull();
        var span = _collector.SpansIn(root).Should().ContainSingle().Subject;
        // Unknown email and wrong password are indistinguishable in telemetry.
        span.GetTagItem(QuotesTelemetry.Tags.AuthOutcome).Should().Be("failure");
        AllTagValues(span).Should().NotContain(v => v.Contains(email) || v.Contains(password));
    }

    [Fact]
    public async Task RotateAsync_WithActiveToken_TagsRotated_WithoutTokenOrHash()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = CreateRefreshService(database.Context);
        var user = await AddUserAsync(database.Context);
        var rawToken = await service.CreateAsync(user, CancellationToken.None);

        using var root = SpanCollector.StartRoot();
        var result = await service.RotateAsync(rawToken, CancellationToken.None);
        root.Stop();

        result.RefreshToken.Should().NotBeNull();
        var span = _collector.SpansIn(root).Should().ContainSingle().Subject;
        span.OperationName.Should().Be(QuotesTelemetry.Spans.RefreshTokenRotate);
        span.GetTagItem(QuotesTelemetry.Tags.RefreshTokenOutcome).Should().Be("rotated");
        AllTagValues(span).Should().NotContain(v =>
            v.Contains(rawToken) || v.Contains(HashToken(rawToken)) ||
            v.Contains(result.RefreshToken!));
    }

    [Fact]
    public async Task RotateAsync_WithUnknownToken_TagsNotFound()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = CreateRefreshService(database.Context);

        var outcome = await RotateAndGetOutcomeAsync(service, "does-not-exist");

        outcome.Should().Be("not_found");
    }

    [Fact]
    public async Task RotateAsync_WithExpiredToken_TagsExpired()
    {
        await using var database = await TestDatabase.CreateAsync();
        var user = await AddUserAsync(database.Context);
        database.Context.RefreshTokens.Add(new RefreshToken(
            user.Id, HashToken("expired-token"), Now.AddSeconds(-1).UtcDateTime, Guid.NewGuid()));
        await database.Context.SaveChangesAsync();
        var service = CreateRefreshService(database.Context);

        var outcome = await RotateAndGetOutcomeAsync(service, "expired-token");

        outcome.Should().Be("expired");
    }

    [Fact]
    public async Task RotateAsync_WithRevokedTokenWithoutReplacement_TagsRevoked()
    {
        await using var database = await TestDatabase.CreateAsync();
        var user = await AddUserAsync(database.Context);
        var token = new RefreshToken(
            user.Id, HashToken("revoked-token"), Now.AddDays(1).UtcDateTime, Guid.NewGuid());
        token.Revoke(Now);
        database.Context.RefreshTokens.Add(token);
        await database.Context.SaveChangesAsync();
        var service = CreateRefreshService(database.Context);

        var outcome = await RotateAndGetOutcomeAsync(service, "revoked-token");

        outcome.Should().Be("revoked");
    }

    [Fact]
    public async Task RotateAsync_WhenRotatedTokenIsReused_TagsReuseDetected()
    {
        await using var database = await TestDatabase.CreateAsync();
        var service = CreateRefreshService(database.Context);
        var user = await AddUserAsync(database.Context);
        var tokenA = await service.CreateAsync(user, CancellationToken.None);
        await service.RotateAsync(tokenA, CancellationToken.None);

        var outcome = await RotateAndGetOutcomeAsync(service, tokenA);

        outcome.Should().Be("reuse_detected");
    }

    [Fact]
    public async Task RotateAsync_WhenDatabaseFails_MarksSpanAsErrorWithExceptionEvent()
    {
        var database = await TestDatabase.CreateAsync();
        var service = CreateRefreshService(database.Context);
        await database.DisposeAsync();

        using var root = SpanCollector.StartRoot();
        var act = () => service.RotateAsync("any-token", CancellationToken.None);
        await act.Should().ThrowAsync<ObjectDisposedException>();
        root.Stop();

        var span = _collector.SpansIn(root).Should().ContainSingle().Subject;
        span.Status.Should().Be(ActivityStatusCode.Error);
        span.Events.Should().Contain(e => e.Name == "exception");
        span.GetTagItem(QuotesTelemetry.Tags.RefreshTokenOutcome).Should().BeNull();
    }

    private async Task<string?> RotateAndGetOutcomeAsync(RefreshTokenService service, string rawToken)
    {
        using var root = SpanCollector.StartRoot();
        await service.RotateAsync(rawToken, CancellationToken.None);
        root.Stop();

        var span = _collector.SpansIn(root).Should().ContainSingle().Subject;
        span.OperationName.Should().Be(QuotesTelemetry.Spans.RefreshTokenRotate);
        span.Status.Should().Be(ActivityStatusCode.Unset);
        AllTagValues(span).Should().NotContain(v => v.Contains(rawToken) || v.Contains(HashToken(rawToken)));
        return span.GetTagItem(QuotesTelemetry.Tags.RefreshTokenOutcome) as string;
    }

    private static IEnumerable<string> AllTagValues(Activity span) =>
        span.TagObjects.Select(tag => tag.Value?.ToString() ?? string.Empty)
            .Append(span.DisplayName)
            .Append(span.StatusDescription ?? string.Empty);

    private static RefreshTokenService CreateRefreshService(QuotesDbContext context)
    {
        return new RefreshTokenService(
            context,
            Options.Create(new JwtOptions
            {
                SigningKey = "01234567890123456789012345678901",
                Issuer = "quotes-tests",
                Audience = "quotes-tests-client",
                AccessTokenLifetime = TimeSpan.FromMinutes(15),
                RefreshTokenLifetime = TimeSpan.FromDays(7)
            }),
            NullLogger<RefreshTokenService>.Instance,
            new FakeClock { UtcNow = Now });
    }

    private static async Task<User> AddUserAsync(QuotesDbContext context)
    {
        var user = new User("user@example.com", "password-hash");
        context.Users.Add(user);
        await context.SaveChangesAsync();
        return user;
    }

    private static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private sealed class TestDatabase : IAsyncDisposable
    {
        private TestDatabase(SqliteConnection connection, QuotesDbContext context)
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
