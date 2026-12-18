using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using QuotesApi.Configuration;

namespace QuotesApi.Tests;

/// <summary>
/// Fail-fast options validation through the real host: a bad setting stops the
/// app at startup with a clear error instead of failing on the first login.
/// </summary>
[Collection(SqlServerFixture.CollectionName)]
public class ConfigurationIntegrationTests
{
    [Theory]
    [InlineData("Jwt:SigningKey", "short-signing-key", "Jwt:SigningKey must be at least 32 bytes")]
    [InlineData("Jwt:AccessTokenLifetime", "00:00:00", "AccessTokenLifetime")]
    [InlineData("Jwt:RefreshTokenLifetime", "200.00:00:00", "RefreshTokenLifetime")]
    [InlineData("Jwt:Issuer", "", "Issuer")]
    [InlineData("EntraId:TenantId", "", "TenantId")]
    public async Task Startup_WithInvalidConfiguration_FailsFastWithClearError(
        string key, string value, string expectedMessage)
    {
        await using var factory = new TestWebApplicationFactory();
        var misconfigured = factory.WithWebHostBuilder(builder => builder.UseSetting(key, value));

        var exception = FluentActions.Invoking(() => misconfigured.CreateClient())
            .Should().Throw<OptionsValidationException>().Which;

        exception.Message.Should().Contain(expectedMessage);
        // The error must never echo a (possibly real) signing key back.
        if (key == "Jwt:SigningKey")
            exception.Message.Should().NotContain(value);
    }

    [Fact]
    public async Task Startup_WithValidConfiguration_ExposesTypedJwtOptions()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();

        var jwt = factory.Services.GetRequiredService<IOptions<JwtOptions>>().Value;

        jwt.SigningKey.Should().NotBeNullOrEmpty();
        jwt.HasValidSigningKeyLength.Should().BeTrue();
        jwt.Issuer.Should().Be("QuotesApi");
        jwt.RefreshTokenLifetime.Should().Be(TimeSpan.FromDays(7));
    }
}
