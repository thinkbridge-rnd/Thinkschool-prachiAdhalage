using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using QuotesApi.Configuration;

namespace Quotes.Tests.Unit.Configuration;

/// <summary>
/// Uses the standard WebApplication.CreateBuilder loading (same as Program.cs)
/// against the API's real appsettings files, copied to the test output folder.
/// Precedence: environment variables > appsettings.{Environment}.json > appsettings.json.
/// </summary>
public class ConfigurationPrecedenceTests
{
    // Jwt:AccessTokenLifetime is 00:15:00 in appsettings.json;
    // appsettings.Development.json does not override it.
    private const string LifetimeVariable = "Jwt__AccessTokenLifetime";
    private const string SigningKeyVariable = "Jwt__SigningKey";

    [Fact]
    public void AppsettingsJson_IsTheDefault()
    {
        var jwt = BindJwtOptions("Production");

        jwt.AccessTokenLifetime.Should().Be(TimeSpan.FromMinutes(15));
        // Day 4 piece 1: production refresh tokens last seven days.
        jwt.RefreshTokenLifetime.Should().Be(TimeSpan.FromDays(7));
        jwt.Issuer.Should().Be("QuotesApi");
    }

    [Fact]
    public void Development_WithoutJwtOverride_InheritsAppsettingsJson()
    {
        var jwt = BindJwtOptions("Development");

        jwt.AccessTokenLifetime.Should().Be(TimeSpan.FromMinutes(15));
        // Keys missing from appsettings.Development.json still come from appsettings.json.
        jwt.Issuer.Should().Be("QuotesApi");
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Development")]
    public void EnvironmentVariable_OverridesBothJsonFiles(string environment)
    {
        var jwt = WithEnvironmentVariable(LifetimeVariable, "00:05:00",
            () => BindJwtOptions(environment));

        jwt.AccessTokenLifetime.Should().Be(TimeSpan.FromMinutes(5));
    }

    [Fact]
    public void SigningKey_FromEnvironmentVariable_BindsToJwtOptions()
    {
        // Production path: an app setting named Jwt__SigningKey (whose value can be
        // an Azure Key Vault reference) reaches the app as this environment variable.
        const string key = "env-variable-signing-key-not-a-real-secret";

        var jwt = WithEnvironmentVariable(SigningKeyVariable, key,
            () => BindJwtOptions("Production"));

        jwt.SigningKey.Should().Be(key);
    }

    [Theory]
    [InlineData("appsettings.json")]
    [InlineData("appsettings.Development.json")]
    public void CommittedJsonFiles_ContainNoSecrets(string file)
    {
        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile(file, optional: false)
            .Build();

        configuration.AsEnumerable().Select(pair => pair.Key).Should().NotContain(key =>
            key.Contains("Secret", StringComparison.OrdinalIgnoreCase) ||
            key.Contains("SigningKey", StringComparison.OrdinalIgnoreCase) ||
            key.Contains("Password", StringComparison.OrdinalIgnoreCase));
    }

    private static JwtOptions BindJwtOptions(string environment)
    {
        // ApplicationName stays the test host, so no developer User Secrets are
        // loaded and the results do not depend on the machine running the tests.
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = environment,
            ContentRootPath = AppContext.BaseDirectory
        });

        return builder.Configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>()!;
    }

    private static T WithEnvironmentVariable<T>(string name, string value, Func<T> action)
    {
        var previous = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, value);
        try
        {
            return action();
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, previous);
        }
    }
}
