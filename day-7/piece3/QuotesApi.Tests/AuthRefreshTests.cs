using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Auth;
using QuotesApi.Data;

namespace QuotesApi.Tests;

[Collection(SqlServerFixture.CollectionName)]
public class AuthRefreshTests
{
    [Theory]
    [InlineData("missing@example.com", "WrongPassword123!")]
    [InlineData("test@example.com", "WrongPassword123!")]
    public async Task Login_WithInvalidCredentials_ReturnsUnauthorized(
        string email,
        string password)
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest(email, password));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Login_WithValidCredentials_ReturnsTokensAndPersistsHash()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest("test@example.com", "TestPassword123!"));
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.GetProperty("access_token").GetString().Should().NotBeNullOrWhiteSpace();
        body.GetProperty("refresh_token").GetString().Should().NotBeNullOrWhiteSpace();
        body.GetProperty("expires_in").GetInt32().Should().BeGreaterThan(0);

        var rawToken = body.GetProperty("refresh_token").GetString()!;
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
        var storedToken = await db.RefreshTokens
            .Include(token => token.User)
            .SingleAsync();
        storedToken.TokenHash.Should().NotBe(rawToken);
        storedToken.User.Email.Should().Be("test@example.com");
    }

    [Fact]
    public async Task RefreshToken_ReusingRotatedToken_Returns401AndRevokesWholeFamily()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();

        var tokenA = await LoginAsync(client);

        var tokenB = await RotateAsync(client, tokenA);

        using var replayA = await client.PostAsJsonAsync(
            "/api/auth/refresh", new RefreshRequest(tokenA));

        Assert.Equal(HttpStatusCode.Unauthorized, replayA.StatusCode);

        using var useB = await client.PostAsJsonAsync(
            "/api/auth/refresh", new RefreshRequest(tokenB));

        Assert.Equal(HttpStatusCode.Unauthorized, useB.StatusCode);

        await AssertSingleFamilyFullyRevokedAsync(factory);
    }

    [Fact]
    public async Task RefreshToken_WithUnknownToken_Returns401()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync(
            "/api/auth/refresh", new RefreshRequest("unknown-refresh-token"));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task RefreshToken_ConcurrentRotation_AllowsExactlyOneSuccess()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();
        var tokenA = await LoginAsync(client);

        var first = client.PostAsJsonAsync(
            "/api/auth/refresh", new RefreshRequest(tokenA));
        var second = client.PostAsJsonAsync(
            "/api/auth/refresh", new RefreshRequest(tokenA));
        var responses = await Task.WhenAll(first, second);

        responses.Count(response => response.StatusCode == HttpStatusCode.OK)
            .Should().Be(1);
        responses.Count(response => response.StatusCode == HttpStatusCode.Unauthorized)
            .Should().Be(1);

        foreach (var response in responses)
            response.Dispose();

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
        var family = await db.RefreshTokens.ToListAsync();
        family.Should().HaveCount(2);
        family.Select(token => token.FamilyId).Distinct().Should().ContainSingle();
    }

    [Fact]
    public async Task RefreshToken_AtExpiryBoundary_Returns401AndRevokesToken()
    {
        var fakeClock = new QuotesApi.Common.FakeClock
        {
            UtcNow = new DateTimeOffset(2030, 1, 2, 3, 4, 5, TimeSpan.Zero)
        };
        await using var factory = new TestWebApplicationFactory(
            clockOverride: fakeClock);
        using var client = factory.CreateClient();
        const string rawToken = "known-expired-refresh-token";
        const string family = "456e8400-e29b-41d4-a716-446655440000";

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
            var user = await db.Users.SingleAsync(
                value => value.Email == "test@example.com");
            db.RefreshTokens.Add(new QuotesApi.Models.RefreshToken(
                user.Id,
                HashToken(rawToken),
                fakeClock.UtcNow.UtcDateTime,
                Guid.Parse(family)));
            await db.SaveChangesAsync();
        }

        using var response = await client.PostAsJsonAsync(
            "/api/auth/refresh", new RefreshRequest(rawToken));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        using var verificationScope = factory.Services.CreateScope();
        var verificationDb = verificationScope.ServiceProvider
            .GetRequiredService<QuotesDbContext>();
        var expiredToken = await verificationDb.RefreshTokens.SingleAsync();
        expiredToken.IsRevoked.Should().BeTrue();
        expiredToken.RevokedAt.Should().Be(fakeClock.UtcNow.UtcDateTime);
    }

    [Fact]
    public async Task Logout_WithValidRefreshToken_RevokesTokenAndRejectsReuse()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();
        var refreshToken = await LoginAsync(client);

        using var logout = await client.PostAsJsonAsync(
            "/api/auth/logout", new RefreshRequest(refreshToken));
        using var repeatedLogout = await client.PostAsJsonAsync(
            "/api/auth/logout", new RefreshRequest(refreshToken));

        logout.StatusCode.Should().Be(HttpStatusCode.OK);
        repeatedLogout.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
        (await db.RefreshTokens.SingleAsync()).IsRevoked.Should().BeTrue();
    }

    private static async Task<string> LoginAsync(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new LoginRequest("test@example.com", "TestPassword123!"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return await ReadRefreshTokenAsync(response);
    }

    private static async Task<string> RotateAsync(
        HttpClient client,
        string refreshToken)
    {
        using var response = await client.PostAsJsonAsync(
            "/api/auth/refresh", new RefreshRequest(refreshToken));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return await ReadRefreshTokenAsync(response);
    }

    private static async Task<string> ReadRefreshTokenAsync(
        HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        return body.GetProperty("refresh_token").GetString()!;
    }

    private static async Task AssertSingleFamilyFullyRevokedAsync(
        TestWebApplicationFactory factory)
    {
        using var scope = factory.Services.CreateScope();

        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();

        var tokens = await db.RefreshTokens.ToListAsync();

        Assert.Equal(2, tokens.Count);
        Assert.Single(tokens.Select(t => t.FamilyId).Distinct());
        Assert.All(tokens, t => Assert.NotNull(t.RevokedAt));
    }

    private static string HashToken(string token) =>
        Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}
