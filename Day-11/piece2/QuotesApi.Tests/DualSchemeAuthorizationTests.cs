using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace QuotesApi.Tests;

/// <summary>
/// can-edit-quotes (POST /api/quotes) with real JWTs routed by DynamicBearer to
/// InternalJwt or EntraJwt. Nothing in the auth pipeline is replaced except
/// where EntraJwt gets its signing keys: a local RSA key stands in for the
/// tenant's published keys, so no call to login.microsoftonline.com is made.
/// Issuer, audience and lifetime are still validated as configured.
/// </summary>
[Collection(SqlServerFixture.CollectionName)]
public class DualSchemeAuthorizationTests
{
    private static readonly RsaSecurityKey EntraTestKey =
        new(RSA.Create(2048)) { KeyId = "entra-test-key" };

    [Fact]
    public async Task PostQuote_WithoutAuthorizationHeader_Returns401()
    {
        await using var factory = new TestWebApplicationFactory();
        var app = WithEntraTestKeys(factory);
        using var client = app.CreateClient();

        using var response = await PostQuoteAsync(client, bearerToken: null);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task PostQuote_WithInternalJwtScopeQuotesWrite_Returns201()
    {
        await using var factory = new TestWebApplicationFactory();
        var app = WithEntraTestKeys(factory);
        using var client = app.CreateClient();

        var token = MintInternalJwt(app, scope: "quotes.write");

        using var response = await PostQuoteAsync(client, token);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task PostQuote_WithEntraScpListContainingQuotesWrite_Returns201()
    {
        await using var factory = new TestWebApplicationFactory();
        var app = WithEntraTestKeys(factory);
        using var client = app.CreateClient();

        var token = MintEntraJwt(app, new Dictionary<string, object>
        {
            ["scp"] = "quotes.read quotes.write"
        });

        using var response = await PostQuoteAsync(client, token);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task PostQuote_WithEntraAppRoleQuotesWrite_Returns201()
    {
        await using var factory = new TestWebApplicationFactory();
        var app = WithEntraTestKeys(factory);
        using var client = app.CreateClient();

        var token = MintEntraJwt(app, new Dictionary<string, object>
        {
            ["roles"] = new[] { "quotes.write" }
        });

        using var response = await PostQuoteAsync(client, token);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Theory]
    [InlineData("quotes.read")]
    [InlineData("quotes.writer quotes.read")]   // exact match only, no prefix match
    [InlineData("Quotes.Write")]                // case-sensitive
    [InlineData("quotes.read,quotes.write")]    // Entra separates with spaces, not commas
    public async Task PostQuote_WithEntraScpWithoutQuotesWrite_Returns403(string scp)
    {
        await using var factory = new TestWebApplicationFactory();
        var app = WithEntraTestKeys(factory);
        using var client = app.CreateClient();

        var token = MintEntraJwt(app, new Dictionary<string, object>
        {
            ["scp"] = scp
        });

        using var response = await PostQuoteAsync(client, token);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task PostQuote_WithEntraJwtSignedByUnknownKey_Returns401()
    {
        await using var factory = new TestWebApplicationFactory();
        var app = WithEntraTestKeys(factory);
        using var client = app.CreateClient();

        var otherKey = new RsaSecurityKey(RSA.Create(2048)) { KeyId = "entra-test-key" };
        var token = MintEntraJwt(app, new Dictionary<string, object>
        {
            ["scp"] = "quotes.write"
        }, signingKey: otherKey);

        using var response = await PostQuoteAsync(client, token);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ---- helpers ----

    // Derived factory: same database and settings as `factory`, plus local Entra keys.
    // Disposed together with `factory`.
    private static WebApplicationFactory<Program> WithEntraTestKeys(TestWebApplicationFactory factory) =>
        factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
                services.PostConfigure<JwtBearerOptions>("EntraJwt", options =>
                {
                    var issuer = options.TokenValidationParameters.ValidIssuer;
                    var configuration = new OpenIdConnectConfiguration { Issuer = issuer };
                    configuration.SigningKeys.Add(EntraTestKey);

                    options.ConfigurationManager =
                        new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
                })));

    private static string MintInternalJwt(WebApplicationFactory<Program> app, string scope)
    {
        var configuration = app.Services.GetRequiredService<IConfiguration>();

        var token = new JwtSecurityToken(
            issuer: configuration["Jwt:Issuer"],
            audience: configuration["Jwt:Audience"],
            claims:
            [
                new Claim(ClaimTypes.NameIdentifier, "internal-user-1"),
                new Claim("scope", scope)
            ],
            notBefore: DateTime.UtcNow.AddMinutes(-1),
            expires: DateTime.UtcNow.AddMinutes(15),
            signingCredentials: new SigningCredentials(
                new SymmetricSecurityKey(
                    Encoding.UTF8.GetBytes(
                        configuration["Jwt:SigningKey"] ?? configuration["Jwt:Secret"]!)),
                SecurityAlgorithms.HmacSha256));

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    /// <summary>
    /// An Entra v2-style access token: iss = the configured authority (so
    /// DynamicBearer forwards to EntraJwt), aud = the API's client id, and
    /// "sub" which the handler maps to NameIdentifier (needed by POST).
    /// </summary>
    private static string MintEntraJwt(
        WebApplicationFactory<Program> app,
        Dictionary<string, object> permissionClaims,
        SecurityKey? signingKey = null)
    {
        // This API reads EntraId:* straight from configuration (no typed
        // EntraIdOptions), so take issuer and audience from the EntraJwt bearer
        // options it built: the token then matches exactly what it validates.
        var entraJwt = app.Services
            .GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get("EntraJwt");
        var configuration = app.Services.GetRequiredService<IConfiguration>();

        var claims = new Dictionary<string, object>(permissionClaims)
        {
            ["sub"] = "entra-user-1",
            ["tid"] = configuration["EntraId:TenantId"] ?? string.Empty
        };

        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = entraJwt.TokenValidationParameters.ValidIssuer,
            Audience = entraJwt.TokenValidationParameters.ValidAudiences.First(),
            NotBefore = DateTime.UtcNow.AddMinutes(-1),
            Expires = DateTime.UtcNow.AddMinutes(15),
            Claims = claims,
            SigningCredentials = new SigningCredentials(
                signingKey ?? EntraTestKey, SecurityAlgorithms.RsaSha256)
        });
    }

    private static Task<HttpResponseMessage> PostQuoteAsync(HttpClient client, string? bearerToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/quotes")
        {
            Content = JsonContent.Create(new CreateQuoteRequest(
                "Test Author", "Test quote text."))
        };

        if (bearerToken is not null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);

        return client.SendAsync(request);
    }
}
