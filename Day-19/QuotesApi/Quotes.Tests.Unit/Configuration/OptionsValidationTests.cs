using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using QuotesApi.Configuration;

namespace Quotes.Tests.Unit.Configuration;

/// <summary>
/// Binding and startup validation of the typed options registered by
/// AddQuotesOptions. IAsyncStartupValidator is what the host runs for
/// ValidateOnStart, so these tests exercise the real fail-fast path.
/// </summary>
public class OptionsValidationTests
{
    private const string ValidKey = "unit-tests-signing-key-not-a-real-secret";

    private static Dictionary<string, string?> ValidSettings() => new()
    {
        ["Jwt:SigningKey"] = ValidKey,
        ["Jwt:Issuer"] = "QuotesApi",
        ["Jwt:Audience"] = "QuotesApiClient",
        ["Jwt:AccessTokenLifetime"] = "00:15:00",
        ["Jwt:RefreshTokenLifetime"] = "7.00:00:00",
        ["EntraId:TenantId"] = "tenant",
        ["EntraId:ClientId"] = "client",
        ["EntraId:Audience"] = "api://client"
    };

    [Fact]
    public void ValidConfiguration_BindsEveryJwtAndEntraIdSetting()
    {
        using var provider = BuildProvider(ValidSettings());

        FluentActions.Invoking(() => ValidateOnStart(provider)).Should().NotThrow();

        var jwt = provider.GetRequiredService<IOptions<JwtOptions>>().Value;
        jwt.SigningKey.Should().Be(ValidKey);
        jwt.Issuer.Should().Be("QuotesApi");
        jwt.Audience.Should().Be("QuotesApiClient");
        jwt.AccessTokenLifetime.Should().Be(TimeSpan.FromMinutes(15));
        jwt.RefreshTokenLifetime.Should().Be(TimeSpan.FromDays(7));

        var entraId = provider.GetRequiredService<IOptions<EntraIdOptions>>().Value;
        entraId.TenantId.Should().Be("tenant");
        entraId.ClientId.Should().Be("client");
        entraId.Audience.Should().Be("api://client");
        entraId.Authority.Should().Be("https://login.microsoftonline.com/tenant/v2.0");
    }

    [Theory]
    [InlineData("Jwt:SigningKey", "SigningKey")]
    [InlineData("Jwt:Issuer", "Issuer")]
    [InlineData("Jwt:Audience", "Audience")]
    [InlineData("Jwt:AccessTokenLifetime", "AccessTokenLifetime")]
    [InlineData("Jwt:RefreshTokenLifetime", "RefreshTokenLifetime")]
    [InlineData("EntraId:TenantId", "TenantId")]
    [InlineData("EntraId:ClientId", "ClientId")]
    [InlineData("EntraId:Audience", "Audience")]
    public void MissingRequiredSetting_FailsAtStartupNamingTheSetting(
        string key, string member)
    {
        var settings = ValidSettings();
        settings.Remove(key);
        using var provider = BuildProvider(settings);

        FluentActions.Invoking(() => ValidateOnStart(provider))
            .Should().Throw<OptionsValidationException>()
            .Which.Message.Should().Contain(member);
    }

    [Fact]
    public void ShortSigningKey_FailsAtStartup_WithoutRevealingTheKey()
    {
        const string shortKey = "too-short-key-value";
        var settings = ValidSettings();
        settings["Jwt:SigningKey"] = shortKey;
        using var provider = BuildProvider(settings);

        var exception = FluentActions.Invoking(() => ValidateOnStart(provider))
            .Should().Throw<OptionsValidationException>().Which;

        exception.Message.Should().Contain("Jwt:SigningKey must be at least 32 bytes");
        exception.Message.Should().NotContain(shortKey);
    }

    [Theory]
    [InlineData("Jwt:AccessTokenLifetime", "00:00:00")]
    [InlineData("Jwt:AccessTokenLifetime", "-00:05:00")]
    [InlineData("Jwt:AccessTokenLifetime", "2.00:00:00")]
    [InlineData("Jwt:RefreshTokenLifetime", "01:00:00")]
    public void OutOfRangeLifetime_FailsAtStartup(string key, string value)
    {
        var settings = ValidSettings();
        settings[key] = value;
        using var provider = BuildProvider(settings);

        FluentActions.Invoking(() => ValidateOnStart(provider))
            .Should().Throw<OptionsValidationException>()
            .Which.Message.Should().Contain(key.Split(':')[1]);
    }

    [Fact]
    public void JwtOptions_ToString_DoesNotContainSigningKey()
    {
        var options = new JwtOptions { SigningKey = ValidKey, Issuer = "QuotesApi" };

        options.ToString().Should().NotContain(ValidKey)
            .And.Contain("SigningKey = ***")
            .And.Contain("Issuer = QuotesApi");
    }

    // Older names still used by local User Secrets: Jwt:Secret, Jwt:ExpiryMinutes,
    // Jwt:RefreshTokenDays. They fill the typed options when the new name is absent.
    [Fact]
    public void LegacySettingNames_BindToJwtOptions()
    {
        var settings = ValidSettings();
        settings.Remove("Jwt:SigningKey");
        settings.Remove("Jwt:AccessTokenLifetime");
        settings.Remove("Jwt:RefreshTokenLifetime");
        settings["Jwt:Secret"] = ValidKey;
        settings["Jwt:ExpiryMinutes"] = "20";
        settings["Jwt:RefreshTokenDays"] = "3";
        using var provider = BuildProvider(settings);

        FluentActions.Invoking(() => ValidateOnStart(provider)).Should().NotThrow();

        var jwt = provider.GetRequiredService<IOptions<JwtOptions>>().Value;
        jwt.SigningKey.Should().Be(ValidKey);
        jwt.AccessTokenLifetime.Should().Be(TimeSpan.FromMinutes(20));
        jwt.RefreshTokenLifetime.Should().Be(TimeSpan.FromDays(3));
    }

    [Fact]
    public void NewSettingNames_WinOverLegacyNames()
    {
        var settings = ValidSettings();
        settings["Jwt:Secret"] = "legacy-secret-that-must-not-be-used-0123456789";
        settings["Jwt:ExpiryMinutes"] = "20";
        settings["Jwt:RefreshTokenDays"] = "3";
        using var provider = BuildProvider(settings);

        var jwt = provider.GetRequiredService<IOptions<JwtOptions>>().Value;
        jwt.SigningKey.Should().Be(ValidKey);
        jwt.AccessTokenLifetime.Should().Be(TimeSpan.FromMinutes(15));
        jwt.RefreshTokenLifetime.Should().Be(TimeSpan.FromDays(7));
    }

    [Theory]
    [InlineData("Jwt:ExpiryMinutes", "0", "AccessTokenLifetime")]
    [InlineData("Jwt:ExpiryMinutes", "-1", "AccessTokenLifetime")]
    [InlineData("Jwt:RefreshTokenDays", "0", "RefreshTokenLifetime")]
    public void InvalidLegacyLifetime_FailsAtStartup(string key, string value, string member)
    {
        var settings = ValidSettings();
        settings.Remove("Jwt:AccessTokenLifetime");
        settings.Remove("Jwt:RefreshTokenLifetime");
        settings["Jwt:ExpiryMinutes"] = "15";
        settings["Jwt:RefreshTokenDays"] = "7";
        settings[key] = value;
        using var provider = BuildProvider(settings);

        FluentActions.Invoking(() => ValidateOnStart(provider))
            .Should().Throw<OptionsValidationException>()
            .Which.Message.Should().Contain(member);
    }

    private static ServiceProvider BuildProvider(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();

        var services = new ServiceCollection();
        services.AddQuotesOptions(configuration);
        return services.BuildServiceProvider();
    }

    private static void ValidateOnStart(IServiceProvider provider) =>
        provider.GetRequiredService<IAsyncStartupValidator>()
            .ValidateAsync(CancellationToken.None).GetAwaiter().GetResult();
}
