using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace QuotesApi.Tests;

// Identity used only by tests; sent as request headers instead of a JWT.
public sealed record TestIdentity(string UserId, params string[] Scopes)
{
    public void ApplyTo(HttpRequestHeaders headers)
    {
        headers.Add(TestAuthHandler.UserIdHeader, UserId);

        if (Scopes.Length > 0)
            headers.Add(TestAuthHandler.ScopesHeader, string.Join(',', Scopes));
    }
}

public sealed class TestAuthHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Test";
    public const string UserIdHeader = "X-Test-User-Id";
    public const string ScopesHeader = "X-Test-Scopes";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var userId = Request.Headers[UserIdHeader].ToString();

        if (string.IsNullOrWhiteSpace(userId))
            return Task.FromResult(AuthenticateResult.NoResult());

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId)
        };

        var scopes = Request.Headers[ScopesHeader].ToString();

        claims.AddRange(scopes
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(scope => new Claim("scope", scope)));

        var principal = new ClaimsPrincipal(
            new ClaimsIdentity(claims, SchemeName));

        return Task.FromResult(AuthenticateResult.Success(
            new AuthenticationTicket(principal, SchemeName)));
    }
}
