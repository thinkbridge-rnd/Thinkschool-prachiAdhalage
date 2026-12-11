using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using QuotesApi.Configuration;

namespace Quotes.Tests.Unit.Configuration;

public class OptionsConfigurationTests
{
    private const string ValidKey = "unit-tests-only-signing-key-0123456789";

    private static Dictionary<string, string?> ValidSettings() => new()
    {
        ["Jwt:SigningKey"] = ValidKey,
        ["Jwt:Issuer"] = "QuotesApi",
        ["Jwt:Audience"] = "QuotesApiClient",
        ["Jwt:ExpiryMinutes"] = "15",
        ["Jwt:RefreshTokenDays"] = "7",
        ["EntraId:TenantId"] = "tenant",
        ["EntraId:ClientId"] = "client",
        ["EntraId:Audience"] = "api://client"
    };

    private static ServiceProvider BuildProvider(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings)
            .Build();

        return new ServiceCollection()
            .AddQuotesOptions(configuration)
            .BuildServiceProvider();
    }

    private static Task ValidateAsync(ServiceProvider provider) =>
        provider.GetRequiredService<IAsyncStartupValidator>().ValidateAsync();

    [Fact]
    public async Task AddQuotesOptions_BindsJwtAndEntraIdSections()
    {
        using var provider = BuildProvider(ValidSettings());

        await ValidateAsync(provider);

        var jwt = provider.GetRequiredService<IOptions<JwtOptions>>().Value;
        jwt.SigningKey.Should().Be(ValidKey);
        jwt.Issuer.Should().Be("QuotesApi");
        jwt.Audience.Should().Be("QuotesApiClient");
        jwt.ExpiryMinutes.Should().Be(15);
        jwt.RefreshTokenDays.Should().Be(7);

        var entra = provider.GetRequiredService<IOptions<EntraIdOptions>>().Value;
        entra.ClientId.Should().Be("client");
        entra.Audience.Should().Be("api://client");
        entra.Authority.Should().Be("https://login.microsoftonline.com/tenant/v2.0");
    }

    [Theory]
    [InlineData("Jwt:SigningKey", null, "SigningKey")]
    [InlineData("Jwt:Issuer", null, "Issuer")]
    [InlineData("Jwt:Audience", null, "Audience")]
    [InlineData("Jwt:ExpiryMinutes", "0", "ExpiryMinutes")]
    [InlineData("Jwt:RefreshTokenDays", "0", "RefreshTokenDays")]
    [InlineData("EntraId:TenantId", null, "TenantId")]
    public async Task StartupValidation_WithInvalidSetting_Fails(
        string key, string? value, string expectedMember)
    {
        var settings = ValidSettings();
        settings[key] = value;
        using var provider = BuildProvider(settings);

        var act = () => ValidateAsync(provider);

        (await act.Should().ThrowAsync<OptionsValidationException>())
            .Which.Message.Should().Contain(expectedMember);
    }

    [Fact]
    public async Task StartupValidation_WithShortSigningKey_FailsWithoutExposingKey()
    {
        const string shortKey = "too-short-secret-value";
        var settings = ValidSettings();
        settings["Jwt:SigningKey"] = shortKey;
        using var provider = BuildProvider(settings);

        var act = () => ValidateAsync(provider);

        var exception = (await act.Should().ThrowAsync<OptionsValidationException>()).Which;
        exception.Message.Should().Contain("Jwt:SigningKey must be at least 32 bytes");
        exception.Message.Should().NotContain(shortKey);
    }

    [Fact]
    public void HostConfiguration_EnvironmentVariablesOverrideJsonFiles()
    {
        const string variable = "Jwt__Issuer";
        Environment.SetEnvironmentVariable(variable, "issuer-from-environment");
        try
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                ContentRootPath = AppContext.BaseDirectory,
                EnvironmentName = "Development"
            });

            // Environment variable beats appsettings.json ("QuotesApi").
            builder.Configuration["Jwt:Issuer"].Should().Be("issuer-from-environment");
            // appsettings.json still supplies values nothing overrides.
            builder.Configuration["Jwt:Audience"].Should().Be("QuotesApiClient");
            // appsettings.Development.json overrides/extends appsettings.json.
            builder.Configuration["Serilog:MinimumLevel:Override:Microsoft.EntityFrameworkCore.Database.Command"]
                .Should().Be("Debug");
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, null);
        }
    }
}
