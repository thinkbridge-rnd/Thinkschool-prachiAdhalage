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
using QuotesApi.Configuration;

namespace QuotesApi.Tests;

/// <summary>
/// Day 17: with ManagedIdentityCaller:Required on, every call to the API must
/// carry an Entra access token issued to the allowed Managed Identity (the
/// gateway) with the Quotes.Gateway app role; the end user's own token travels
/// in X-User-Authorization and the existing user policies still decide.
/// The real pipeline runs; only the Entra signing keys are local (an RSA key
/// stands in for the tenant's published keys), so issuer, audience, lifetime
/// and signature are still validated as configured.
/// </summary>
[Collection(SqlServerFixture.CollectionName)]
public class ManagedIdentityCallerTests
{
    private const string GatewayAppId = "11111111-2222-3333-4444-555555555555";
    private const string UserHeader = "X-User-Authorization";

    private static readonly RsaSecurityKey EntraTestKey =
        new(RSA.Create(2048)) { KeyId = "entra-mi-test-key" };

    [Fact]
    public async Task Health_IsReachableWithoutAnyToken()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = RequiringManagedIdentity(factory).CreateClient();

        using var response = await client.GetAsync("/health");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GetQuotes_WithoutManagedIdentityToken_Returns401()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = RequiringManagedIdentity(factory).CreateClient();

        using var response = await client.GetAsync("/api/quotes?page=1&size=10");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        response.Headers.WwwAuthenticate.ToString().Should().Contain("Bearer");
    }

    [Fact]
    public async Task GetQuotes_WithOnlyTheUsersJwt_Returns401()
    {
        // What a browser calling the API directly sends.
        await using var factory = new TestWebApplicationFactory();
        var app = RequiringManagedIdentity(factory);
        using var client = app.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/quotes?page=1&size=10");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", MintInternalJwt(app));
        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GetQuotes_WithGatewayManagedIdentityToken_Returns200()
    {
        await using var factory = new TestWebApplicationFactory();
        var app = RequiringManagedIdentity(factory);
        using var client = app.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/quotes?page=1&size=10");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", MintManagedIdentityToken(app));
        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GetQuotes_WithRealShapeManagedIdentityTokenWithoutIdtyp_Returns200()
    {
        // The token Azure actually issued to the gateway's Managed Identity has
        // no idtyp claim (it is optional in Entra): roles, azp, oid == sub, no scp.
        await using var factory = new TestWebApplicationFactory();
        var app = RequiringManagedIdentity(factory);
        using var client = app.CreateClient();

        var claims = ManagedIdentityClaims();
        claims.Remove("idtyp");
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/quotes?page=1&size=10");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", MintEntraToken(app, claims));
        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task PostQuote_WithManagedIdentityTokenButNoUserToken_Returns401()
    {
        // The gateway's identity is not a user: its role does not grant quotes.write.
        await using var factory = new TestWebApplicationFactory();
        var app = RequiringManagedIdentity(factory);
        using var client = app.CreateClient();

        using var response = await PostQuoteAsync(client, MintManagedIdentityToken(app), userToken: null);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task PostQuote_WithManagedIdentityTokenAndUsersJwt_Returns201()
    {
        await using var factory = new TestWebApplicationFactory();
        var app = RequiringManagedIdentity(factory);
        using var client = app.CreateClient();

        using var response = await PostQuoteAsync(client, MintManagedIdentityToken(app), MintInternalJwt(app));

        response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task PostQuote_WithManagedIdentityTokenAndEntraUserToken_Returns201()
    {
        // Both tokens are Entra-issued: the caller check must not reuse the
        // user's EntraJwt result (or the other way round) within the request.
        await using var factory = new TestWebApplicationFactory();
        var app = RequiringManagedIdentity(factory);
        using var client = app.CreateClient();

        var entraUser = MintEntraToken(app, new Dictionary<string, object>
        {
            ["sub"] = "entra-user-1",
            ["scp"] = "quotes.write"
        });
        using var response = await PostQuoteAsync(client, MintManagedIdentityToken(app), entraUser);

        response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task PostQuote_WithManagedIdentityTokenAndUserJwtWithoutScope_Returns403()
    {
        // The user policies still decide once the caller is verified.
        await using var factory = new TestWebApplicationFactory();
        var app = RequiringManagedIdentity(factory);
        using var client = app.CreateClient();

        using var response = await PostQuoteAsync(client, MintManagedIdentityToken(app), MintInternalJwt(app, scope: "quotes.read"));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    public static TheoryData<string, string> NotAllowedCallers => new()
    {
        { "another managed identity", "azp" },
        { "missing app role", "roles" },
        { "a user token, not an app token", "idtyp" },
        { "a delegated token without idtyp (has scp)", "scp" },
        { "a token without idtyp whose subject is not the caller", "sub" }
    };

    [Theory]
    [MemberData(nameof(NotAllowedCallers))]
    public async Task GetQuotes_WithValidEntraTokenFromNotAllowedCaller_Returns403(string because, string changedClaim)
    {
        await using var factory = new TestWebApplicationFactory();
        var app = RequiringManagedIdentity(factory);
        using var client = app.CreateClient();

        var claims = ManagedIdentityClaims();
        switch (changedClaim)
        {
            case "azp": claims["azp"] = "99999999-0000-0000-0000-000000000000"; break;
            case "roles": claims["roles"] = new[] { "quotes.write" }; break;
            case "idtyp": claims["idtyp"] = "user"; break;
            case "scp": claims.Remove("idtyp"); claims["scp"] = "access_as_user"; break;
            case "sub": claims.Remove("idtyp"); claims["sub"] = "some-user-subject"; break;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/quotes?page=1&size=10");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", MintEntraToken(app, claims));
        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, because);
    }

    [Fact]
    public async Task GetQuotes_WithManagedIdentityTokenSignedByUnknownKey_Returns401()
    {
        await using var factory = new TestWebApplicationFactory();
        var app = RequiringManagedIdentity(factory);
        using var client = app.CreateClient();

        var forged = MintEntraToken(app, ManagedIdentityClaims(), new RsaSecurityKey(RSA.Create(2048)) { KeyId = "forged" });
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/quotes?page=1&size=10");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", forged);
        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GetQuotes_WhenRequirementIsOff_StillWorksWithoutAnyToken()
    {
        // Default (local development, every other test): unchanged behaviour.
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/quotes?page=1&size=10");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ---- helpers ----

    private static WebApplicationFactory<Program> RequiringManagedIdentity(TestWebApplicationFactory factory) =>
        factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ManagedIdentityCaller:Required", "true");
            builder.UseSetting("ManagedIdentityCaller:AllowedClientAppIds:0", GatewayAppId);
            builder.ConfigureTestServices(services =>
            {
                foreach (var scheme in new[] { ManagedIdentityCallerOptions.SchemeName, "EntraJwt" })
                {
                    services.PostConfigure<JwtBearerOptions>(scheme, options =>
                    {
                        var configuration = new OpenIdConnectConfiguration
                        {
                            Issuer = options.TokenValidationParameters.ValidIssuer
                        };
                        configuration.SigningKeys.Add(EntraTestKey);
                        options.ConfigurationManager =
                            new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
                    });
                }
            });
        });

    private static Dictionary<string, object> ManagedIdentityClaims() => new()
    {
        ["idtyp"] = "app",
        ["azp"] = GatewayAppId,
        ["oid"] = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
        ["sub"] = "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
        ["roles"] = new[] { "Quotes.Gateway" }
    };

    private static string MintManagedIdentityToken(WebApplicationFactory<Program> app) =>
        MintEntraToken(app, ManagedIdentityClaims());

    private static string MintEntraToken(
        WebApplicationFactory<Program> app,
        Dictionary<string, object> claims,
        SecurityKey? signingKey = null)
    {
        var validation = app.Services
            .GetRequiredService<IOptionsMonitor<JwtBearerOptions>>()
            .Get(ManagedIdentityCallerOptions.SchemeName)
            .TokenValidationParameters;
        var configuration = app.Services.GetRequiredService<IConfiguration>();

        var all = new Dictionary<string, object>(claims)
        {
            ["tid"] = configuration["EntraId:TenantId"] ?? string.Empty
        };

        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = validation.ValidIssuer,
            Audience = validation.ValidAudiences.First(),
            NotBefore = DateTime.UtcNow.AddMinutes(-1),
            Expires = DateTime.UtcNow.AddMinutes(15),
            Claims = all,
            SigningCredentials = new SigningCredentials(signingKey ?? EntraTestKey, SecurityAlgorithms.RsaSha256)
        });
    }

    private static string MintInternalJwt(WebApplicationFactory<Program> app, string scope = "quotes.write")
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
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(configuration["Jwt:SigningKey"]!)),
                SecurityAlgorithms.HmacSha256));

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static Task<HttpResponseMessage> PostQuoteAsync(HttpClient client, string managedIdentityToken, string? userToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/quotes")
        {
            Content = JsonContent.Create(new CreateQuoteRequest("Test Author", "Test quote text."))
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", managedIdentityToken);
        if (userToken is not null)
            request.Headers.TryAddWithoutValidation(UserHeader, $"Bearer {userToken}");

        return client.SendAsync(request);
    }
}
