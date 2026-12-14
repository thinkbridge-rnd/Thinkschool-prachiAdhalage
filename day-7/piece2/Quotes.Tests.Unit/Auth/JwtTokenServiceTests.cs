using System.IdentityModel.Tokens.Jwt;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using QuotesApi.Auth;
using QuotesApi.Common;
using QuotesApi.Models;

namespace Quotes.Tests.Unit.Auth;

public class JwtTokenServiceTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void GenerateToken_WithoutSecret_ThrowsInvalidOperationException()
    {
        var configuration = CreateConfiguration(secret: null);
        var service = new JwtTokenService(
            configuration, new FakeClock { UtcNow = Now });

        var act = () => service.GenerateToken(new User("user@example.com", "hash"));

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("JWT secret is missing.");
    }

    [Fact]
    public void GenerateToken_WithShortSecret_ThrowsInvalidOperationException()
    {
        var configuration = CreateConfiguration(secret: "short-secret");
        var service = new JwtTokenService(
            configuration, new FakeClock { UtcNow = Now });

        var act = () => service.GenerateToken(new User("user@example.com", "hash"));

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("JWT secret must be at least 32 bytes.");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void GenerateToken_WithNonPositiveExpiry_ThrowsInvalidOperationException(
        int expiryMinutes)
    {
        var configuration = CreateConfiguration(expiryMinutes: expiryMinutes);
        var service = new JwtTokenService(
            configuration, new FakeClock { UtcNow = Now });

        var act = () => service.GenerateToken(new User("user@example.com", "hash"));

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("JWT expiry must be greater than zero.");
    }

    [Fact]
    public void GenerateToken_WithValidConfiguration_IncludesClaimsAndFakeExpiry()
    {
        const int expiryMinutes = 15;
        var clock = new FakeClock { UtcNow = Now };
        var user = new User("user@example.com", "hash");
        var service = new JwtTokenService(
            CreateConfiguration(expiryMinutes: expiryMinutes), clock);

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

    private static IConfiguration CreateConfiguration(
        string? secret = "01234567890123456789012345678901",
        int expiryMinutes = 15)
    {
        var values = new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "quotes-tests",
            ["Jwt:Audience"] = "quotes-tests-client",
            ["Jwt:ExpiryMinutes"] = expiryMinutes.ToString()
        };

        if (secret is not null)
            values["Jwt:Secret"] = secret;

        return new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();
    }
}
