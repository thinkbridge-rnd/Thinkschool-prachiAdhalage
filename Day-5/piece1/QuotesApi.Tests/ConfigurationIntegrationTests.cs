using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using QuotesApi.Auth;
using QuotesApi.Configuration;
using Serilog.Core;
using Serilog.Events;

namespace QuotesApi.Tests;

/// <summary>
/// Configuration through the real host: environment-variable precedence,
/// fail-fast options validation, and the signing key never reaching logs or responses.
/// The SqlServer collection runs these tests one at a time, so the
/// process-wide environment variable below cannot leak into another test.
/// </summary>
[Collection(SqlServerFixture.CollectionName)]
public class ConfigurationIntegrationTests
{
    [Fact]
    public async Task Login_InDevelopment_UsesAccessTokenLifetimeFromDevelopmentJson()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();

        var body = await LoginAsync(client);

        // appsettings.json: 00:15:00, appsettings.Development.json: 01:00:00.
        body.GetProperty("expires_in").GetInt32().Should().Be(3600);
    }

    [Fact]
    public async Task Login_WithEnvironmentVariable_OverridesJsonAccessTokenLifetime()
    {
        const string name = "Jwt__AccessTokenLifetime";
        var previous = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, "00:05:00");
        try
        {
            await using var factory = new TestWebApplicationFactory();
            using var client = factory.CreateClient();

            var body = await LoginAsync(client);

            body.GetProperty("expires_in").GetInt32().Should().Be(300);
            factory.Services.GetRequiredService<IOptions<JwtOptions>>().Value
                .AccessTokenLifetime.Should().Be(TimeSpan.FromMinutes(5));
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, previous);
        }
    }

    [Theory]
    [InlineData("Jwt:SigningKey", "", "SigningKey")]
    [InlineData("Jwt:SigningKey", "short-signing-key", "Jwt:SigningKey must be at least 32 bytes")]
    [InlineData("Jwt:AccessTokenLifetime", "00:00:00", "AccessTokenLifetime")]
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
        if (key == "Jwt:SigningKey" && value.Length > 0)
            exception.Message.Should().NotContain(value);
    }

    [Fact]
    public async Task SigningKey_NeverAppearsInLogsOrResponses()
    {
        var sink = new InMemorySink();
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.WithWebHostBuilder(builder =>
                builder.ConfigureTestServices(services => services.AddSingleton<ILogEventSink>(sink)))
            .CreateClient();

        var login = await LoginAsync(client);
        using var unauthorized = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest("test@example.com", "WrongPassword123!"));
        using var badToken = await client.GetAsync("/api/quotes");

        var responses = login.GetRawText()
            + await unauthorized.Content.ReadAsStringAsync()
            + await badToken.Content.ReadAsStringAsync();
        responses.Should().NotContain(TestWebApplicationFactory.TestSigningKey);

        sink.Events.Should().NotBeEmpty();
        foreach (var logEvent in sink.Events)
        {
            var text = logEvent.RenderMessage(null)
                + string.Join(' ', logEvent.Properties.Select(p => p.Value.ToString()))
                + logEvent.Exception;
            text.Should().NotContain(TestWebApplicationFactory.TestSigningKey);
        }
    }

    private static async Task<JsonElement> LoginAsync(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest("test@example.com", "TestPassword123!"));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private sealed class InMemorySink : ILogEventSink
    {
        private readonly ConcurrentQueue<LogEvent> _events = new();

        public IReadOnlyList<LogEvent> Events => _events.ToArray();

        public void Emit(LogEvent logEvent) => _events.Enqueue(logEvent);
    }
}
