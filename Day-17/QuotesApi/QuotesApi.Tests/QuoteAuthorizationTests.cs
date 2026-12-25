using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using QuotesApi.Data;

namespace QuotesApi.Tests;

[Collection(SqlServerFixture.CollectionName)]
public class QuoteAuthorizationTests
{
    private const string QuotesWriteScope = "quotes.write";

    private static readonly TestIdentity UserA = new("user-a", QuotesWriteScope);
    private static readonly TestIdentity UserB = new("user-b", QuotesWriteScope);

    [Fact]
    public async Task PostQuote_WithoutAuthentication_Returns401()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();

        using var response = await PostQuoteAsync(client, identity: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task PostQuote_WithMalformedJwt_Returns401()
    {
        await using var factory = new TestWebApplicationFactory(
            useTestAuthentication: false);
        using var client = factory.CreateClient();

        using var response = await PostQuoteWithBearerAsync(client, "not-a-jwt");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task PostQuote_WithoutQuotesWriteScope_Returns403()
    {
        await using var factory = new TestWebApplicationFactory(
            useTestAuthentication: false);
        using var client = factory.CreateClient();
        var token = MintJwt(
            factory,
            DateTime.UtcNow.AddMinutes(15),
            includeQuotesWriteScope: false);

        using var response = await PostQuoteWithBearerAsync(client, token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task PostQuote_WithQuotesWriteScope_Returns201_AndPersistsOwnerId()
    {
        await using var factory = new TestWebApplicationFactory(
            useTestAuthentication: true);
        using var client = factory.CreateClient();

        using var response = await PostQuoteAsync(client, UserB);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var quoteId = await ReadIdAsync(response);

        Assert.Equal(UserB.UserId, await GetPersistedOwnerIdAsync(factory, quoteId));
    }

    [Fact]
    public async Task DeleteQuote_ByNonOwner_Returns403_AndQuoteRemains()
    {
        await using var factory = new TestWebApplicationFactory(
            useTestAuthentication: true);
        using var client = factory.CreateClient();

        var quoteId = await CreateQuoteAsync(client, UserB);

        using var response = await DeleteQuoteAsync(client, quoteId, UserA);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

        using var getResponse = await client.GetAsync($"/api/quotes/{quoteId}");
        Assert.Equal(HttpStatusCode.OK, getResponse.StatusCode);
    }

    [Fact]
    public async Task DeleteQuote_ByOwner_Returns204_AndQuoteIsDeleted()
    {
        await using var factory = new TestWebApplicationFactory(
            useTestAuthentication: true);
        using var client = factory.CreateClient();

        var quoteId = await CreateQuoteAsync(client, UserB);

        Assert.Equal(UserB.UserId, await GetPersistedOwnerIdAsync(factory, quoteId));

        using var response = await DeleteQuoteAsync(client, quoteId, UserB);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        using var getResponse = await client.GetAsync($"/api/quotes/{quoteId}");
        Assert.Equal(HttpStatusCode.NotFound, getResponse.StatusCode);
    }

    [Fact]
    public async Task DeleteQuote_WithoutAuthentication_Returns401()
    {
        await using var factory = new TestWebApplicationFactory(
            useTestAuthentication: true);
        using var client = factory.CreateClient();
        var quoteId = await CreateQuoteAsync(client, UserB);

        using var response = await DeleteQuoteAsync(
            client, quoteId, identity: null);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        using var getResponse = await client.GetAsync($"/api/quotes/{quoteId}");
        getResponse.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task DeleteQuote_WithUnknownId_ReturnsNotFound()
    {
        await using var factory = new TestWebApplicationFactory(
            useTestAuthentication: true);
        using var client = factory.CreateClient();

        using var response = await DeleteQuoteAsync(
            client, 987654, UserA);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task PostQuote_WithExpiredJwt_Returns401()
    {
        await using var factory = new TestWebApplicationFactory(useTestAuthentication: false);
        using var client = factory.CreateClient();

        var token = MintJwt(factory, expiresUtc: DateTime.UtcNow.AddMinutes(-5));

        using var response = await PostQuoteWithBearerAsync(client, token);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task PostQuote_WithValidJwt_Returns201_ControlForExpiredJwt()
    {
        await using var factory = new TestWebApplicationFactory(useTestAuthentication: false);
        using var client = factory.CreateClient();

        var token = MintJwt(factory, expiresUtc: DateTime.UtcNow.AddMinutes(15));

        using var response = await PostQuoteWithBearerAsync(client, token);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task PostQuote_WithWrongSigningKey_Returns401()
    {
        await using var factory = new TestWebApplicationFactory(useTestAuthentication: false);
        using var client = factory.CreateClient();
        var configuration = factory.Services.GetRequiredService<IConfiguration>();
        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes("A_DIFFERENT_SIGNING_KEY_AT_LEAST_32_BYTES")),
            SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(
            issuer: configuration["Jwt:Issuer"],
            audience: configuration["Jwt:Audience"],
            claims: new[] { new Claim("scope", QuotesWriteScope) },
            expires: DateTime.UtcNow.AddMinutes(15),
            signingCredentials: credentials);
        var written = new JwtSecurityTokenHandler().WriteToken(token);

        using var response = await PostQuoteWithBearerAsync(client, written);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData("WrongIssuer", "QuotesApiClient")]
    [InlineData("QuotesApi", "WrongAudience")]
    public async Task PostQuote_WithWrongIssuerOrAudience_Returns401(
        string issuer,
        string audience)
    {
        await using var factory = new TestWebApplicationFactory(useTestAuthentication: false);
        using var client = factory.CreateClient();
        var configuration = factory.Services.GetRequiredService<IConfiguration>();
        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(configuration["Jwt:SigningKey"]!)),
            SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(
            issuer: issuer,
            audience: audience,
            claims: new[] { new Claim("scope", QuotesWriteScope) },
            expires: DateTime.UtcNow.AddMinutes(15),
            signingCredentials: credentials);

        using var response = await PostQuoteWithBearerAsync(
            client,
            new JwtSecurityTokenHandler().WriteToken(token));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    private static string MintJwt(
        TestWebApplicationFactory factory,
        DateTime expiresUtc,
        bool includeQuotesWriteScope = true)
    {
        var configuration = factory.Services.GetRequiredService<IConfiguration>();

        var credentials = new SigningCredentials(
            new SymmetricSecurityKey(
                Encoding.UTF8.GetBytes(configuration["Jwt:SigningKey"]!)),
            SecurityAlgorithms.HmacSha256);

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, UserB.UserId)
        };
        if (includeQuotesWriteScope)
            claims.Add(new Claim("scope", QuotesWriteScope));

        var token = new JwtSecurityToken(
            issuer: configuration["Jwt:Issuer"],
            audience: configuration["Jwt:Audience"],
            claims: claims,
            // notBefore must precede expires, or the constructor throws for past expiry.
            notBefore: DateTime.UtcNow.AddMinutes(-30),
            expires: expiresUtc,
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static Task<HttpResponseMessage> PostQuoteWithBearerAsync(
        HttpClient client,
        string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/quotes")
        {
            Content = JsonContent.Create(new CreateQuoteRequest(
                "Test Author", "Test quote text."))
        };

        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> PostQuoteAsync(
        HttpClient client,
        TestIdentity? identity)
        => SendAsync(client, HttpMethod.Post, "/api/quotes", identity,
            JsonContent.Create(new CreateQuoteRequest(
                "Test Author", "Test quote text.")));

    private static Task<HttpResponseMessage> DeleteQuoteAsync(
        HttpClient client,
        int quoteId,
        TestIdentity? identity)
        => SendAsync(client, HttpMethod.Delete,
            $"/api/quotes/{quoteId}", identity, content: null);

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string url,
        TestIdentity? identity,
        HttpContent? content)
    {
        using var request = new HttpRequestMessage(method, url)
        {
            Content = content
        };

        identity?.ApplyTo(request.Headers);

        return await client.SendAsync(request);
    }

    private static async Task<int> CreateQuoteAsync(
        HttpClient client,
        TestIdentity identity)
    {
        using var response = await PostQuoteAsync(client, identity);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        return await ReadIdAsync(response);
    }

    private static async Task<int> ReadIdAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        return body.GetProperty("id").GetInt32();
    }

    private static async Task<string> GetPersistedOwnerIdAsync(
        TestWebApplicationFactory factory,
        int quoteId)
    {
        using var scope = factory.Services.CreateScope();

        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();

        var quote = await db.Quotes.SingleAsync(q => q.Id == quoteId);

        return quote.OwnerId;
    }
}
