using System.IdentityModel.Tokens.Jwt;
using FluentAssertions;
using Microsoft.Extensions.Options;
using QuotesApi.Auth;
using QuotesApi.Common;
using QuotesApi.Configuration;
using QuotesApi.Models;

namespace Quotes.Tests.Unit.Auth;

public class JwtTokenServiceTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void GenerateToken_WithValidConfiguration_IncludesClaimsAndFakeExpiry()
    {
        const int expiryMinutes = 15;
        var clock = new FakeClock { UtcNow = Now };
        var user = new User("user@example.com", "hash");
        var service = new JwtTokenService(
            CreateOptions(TimeSpan.FromMinutes(expiryMinutes)), clock);

        var generated = service.GenerateToken(user);
        var token = new JwtSecurityTokenHandler().ReadJwtToken(generated.Token);

        generated.ExpiresIn.Should().Be(expiryMinutes * 60);
        token.ValidTo.Should().Be(Now.AddMinutes(expiryMinutes).UtcDateTime);
        token.Claims.Should().Contain(claim =>
            claim.Type == System.Security.Claims.ClaimTypes.NameIdentifier &&
            claim.Value == user.Id.ToString());
        token.Claims.Should().Contain(claim =>
            claim.Type == System.Security.Claims.ClaimTypes.Email &&
            claim.Value == user.Email);
        token.Claims.Should().Contain(claim =>
            claim.Type == "scope" && claim.Value == "quotes.write");
        clock.UtcNow.Should().Be(Now);
    }

    // Startup validation of these values is covered by JwtOptionsValidationTests.
    private static IOptions<JwtOptions> CreateOptions(TimeSpan accessTokenLifetime) =>
        Options.Create(new JwtOptions
        {
            SigningKey = "01234567890123456789012345678901",
            Issuer = "quotes-tests",
            Audience = "quotes-tests-client",
            AccessTokenLifetime = accessTokenLifetime,
            RefreshTokenLifetime = TimeSpan.FromDays(7)
        });
}
