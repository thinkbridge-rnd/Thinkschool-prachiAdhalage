using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using QuotesApi.Auth;
using QuotesApi.Models;
using Serilog.Core;
using Serilog.Events;

namespace QuotesApi.Tests;

/// <summary>
/// End-to-end checks of Serilog + CorrelationMiddleware through the real
/// ASP.NET Core pipeline, real services and a real SQL Server container.
/// Log events are captured by an ILogEventSink registered in DI, which
/// Program.cs wires in through ReadFrom.Services.
/// </summary>
[Collection(SqlServerFixture.CollectionName)]
public class CorrelationLoggingTests
{
    private const string RequestLoggingSource = "Serilog.AspNetCore.RequestLoggingMiddleware";
    private const string ExceptionMiddlewareSource = "QuotesApi.ExceptionMiddleware";
    private const string QuoteRepositorySource = "QuotesApi.QuoteRepository";
    private const string EfCommandSource = "Microsoft.EntityFrameworkCore.Database.Command";

    [Fact]
    public async Task Request_RepositoryLogAndRequestSummary_ShareOneTraceId()
    {
        var sink = new InMemorySink();
        await using var factory = new TestWebApplicationFactory();
        using var client = CreateClient(factory, sink);

        using var response = await client.GetAsync("/api/quotes/987654");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var repositoryWarning = sink.Single(QuoteRepositorySource, "Quote with ID {QuoteId} was not found");
        var summary = sink.Summary("/api/quotes/987654");

        var traceId = TraceIdOf(repositoryWarning);
        traceId.Should().NotBeNullOrWhiteSpace();
        TraceIdOf(summary).Should().Be(traceId);
        PropertyOf(summary, "StatusCode").Should().Be("404");
        PropertyOf(repositoryWarning, "QuoteId").Should().Be("987654");
    }

    [Fact]
    public async Task UnhandledException_ErrorLogAndSummary_CarryTraceIdReturnedInProblemDetails()
    {
        var sink = new InMemorySink();
        await using var factory = new TestWebApplicationFactory();
        using var client = CreateClient(factory, sink, services =>
        {
            services.RemoveAll<IQuoteRepository>();
            services.AddScoped<IQuoteRepository, ThrowingQuoteRepository>();
        });

        using var response = await client.GetAsync("/api/quotes/1");

        // Existing ExceptionMiddleware behaviour is unchanged.
        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/problem+json");
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        var problemTraceId = problem.GetProperty("traceId").GetString();
        problemTraceId.Should().NotBeNullOrWhiteSpace();

        var errorEvent = sink.Single(ExceptionMiddlewareSource, "An unexpected error occurred for {Path}");
        errorEvent.Level.Should().Be(LogEventLevel.Error);
        errorEvent.Exception.Should().BeOfType<InvalidOperationException>()
            .Which.Message.Should().Be(ThrowingQuoteRepository.Message);
        TraceIdOf(errorEvent).Should().Be(problemTraceId);

        var summary = sink.Summary("/api/quotes/1");
        TraceIdOf(summary).Should().Be(problemTraceId);
        PropertyOf(summary, "StatusCode").Should().Be("500");
    }

    [Fact]
    public async Task SeparateRequests_GetDistinctTraceIds_AndNeverShareEvents()
    {
        var sink = new InMemorySink();
        await using var factory = new TestWebApplicationFactory();
        using var client = CreateClient(factory, sink);

        using var first = await client.GetAsync("/api/quotes/111111");
        using var second = await client.GetAsync("/api/quotes/222222");

        var firstTraceId = TraceIdOf(sink.Summary("/api/quotes/111111"));
        var secondTraceId = TraceIdOf(sink.Summary("/api/quotes/222222"));

        firstTraceId.Should().NotBeNullOrWhiteSpace();
        secondTraceId.Should().NotBeNullOrWhiteSpace().And.NotBe(firstTraceId);
        TraceIdOf(sink.RepositoryNotFound("111111")).Should().Be(firstTraceId);
        TraceIdOf(sink.RepositoryNotFound("222222")).Should().Be(secondTraceId);
    }

    [Fact]
    public async Task ConcurrentRequests_EachRequestsEventsCarryOnlyItsOwnTraceId()
    {
        const int requestCount = 20;
        var sink = new InMemorySink();
        await using var factory = new TestWebApplicationFactory();
        using var client = CreateClient(factory, sink);

        var ids = Enumerable.Range(500_001, requestCount).ToArray();
        var responses = await Task.WhenAll(ids.Select(id => client.GetAsync($"/api/quotes/{id}")));
        foreach (var response in responses)
        {
            response.StatusCode.Should().Be(HttpStatusCode.NotFound);
            response.Dispose();
        }

        var traceIds = new HashSet<string>();
        foreach (var id in ids)
        {
            var summaryTraceId = TraceIdOf(sink.Summary($"/api/quotes/{id}"));
            summaryTraceId.Should().NotBeNullOrWhiteSpace();
            TraceIdOf(sink.RepositoryNotFound(id.ToString())).Should().Be(summaryTraceId,
                "the repository warning for quote {0} must belong to the same request", id);
            traceIds.Add(summaryTraceId!);
        }
        traceIds.Should().HaveCount(requestCount);
    }

    [Fact]
    public async Task RequestAfterFailedRequest_DoesNotInheritFailedRequestsTraceId()
    {
        var sink = new InMemorySink();
        await using var factory = new TestWebApplicationFactory();
        using var client = CreateClient(factory, sink, services =>
        {
            services.RemoveAll<IQuoteRepository>();
            services.AddScoped<IQuoteRepository, ThrowingQuoteRepository>();
        });

        using var failed = await client.GetAsync("/api/quotes/1");
        var failedTraceId = (await failed.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("traceId").GetString();
        var eventsAfterFailure = sink.Events.Count;

        // Validation fails before the repository is touched, so this request succeeds with 400.
        using var next = await client.GetAsync("/api/quotes?page=0");
        next.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var nextTraceId = TraceIdOf(sink.Summary("/api/quotes"));
        nextTraceId.Should().NotBeNullOrWhiteSpace().And.NotBe(failedTraceId);
        sink.Events.Skip(eventsAfterFailure)
            .Where(e => TraceIdOf(e) is not null)
            .Should().OnlyContain(e => TraceIdOf(e) == nextTraceId);
    }

    [Fact]
    public async Task EfCoreSqlCommands_InDevelopment_AreLoggedWithTraceId_AndMaskedParameters()
    {
        var sink = new InMemorySink();
        await using var factory = new TestWebApplicationFactory(); // Development environment
        using var client = CreateClient(factory, sink);

        using var response = await client.GetAsync("/api/quotes/333333");

        var traceId = TraceIdOf(sink.Summary("/api/quotes/333333"));
        traceId.Should().NotBeNullOrWhiteSpace();
        var sqlEvents = sink.Events
            .Where(e => PropertyOf(e, "SourceContext") == EfCommandSource && TraceIdOf(e) == traceId)
            .ToList();

        sqlEvents.Should().NotBeEmpty("Development enables EF Core command logging");
        sqlEvents.Should().Contain(e => e.RenderMessage(null).Contains("SELECT"));
        // Sensitive-data logging is off: parameter values are rendered as '?'.
        sqlEvents.Should().Contain(e => e.RenderMessage(null).Contains("='?'"));
        sqlEvents.Should().NotContain(e => e.RenderMessage(null).Contains("333333"));
    }

    [Fact]
    public async Task EfCoreSqlCommands_OutsideDevelopment_AreNotLogged()
    {
        var sink = new InMemorySink();
        await using var factory = new TestWebApplicationFactory();
        using var client = CreateClient(factory, sink, environment: "Production");

        using var response = await client.GetAsync("/api/quotes/444444");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        sink.RepositoryNotFound("444444").Should().NotBeNull();
        sink.Events.Should().NotContain(e => PropertyOf(e, "SourceContext") == EfCommandSource);
    }

    [Fact]
    public async Task AuthFlow_DoesNotLogPasswordsJwtsOrRefreshTokens()
    {
        const string password = "TestPassword123!";
        var sink = new InMemorySink();
        await using var factory = new TestWebApplicationFactory();
        using var client = CreateClient(factory, sink);

        using var badLogin = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest("test@example.com", "WrongSecret987!"));
        badLogin.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        using var login = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest("test@example.com", password));
        var loginBody = await login.Content.ReadFromJsonAsync<JsonElement>();
        var accessToken = loginBody.GetProperty("access_token").GetString()!;
        var refreshToken = loginBody.GetProperty("refresh_token").GetString()!;

        using var refresh = await client.PostAsJsonAsync(
            "/api/auth/refresh", new RefreshRequest(refreshToken));
        var refreshBody = await refresh.Content.ReadFromJsonAsync<JsonElement>();
        var rotatedAccessToken = refreshBody.GetProperty("access_token").GetString()!;
        var rotatedRefreshToken = refreshBody.GetProperty("refresh_token").GetString()!;

        // Reuse of the rotated token triggers the "reuse detected" warning path.
        using var reuse = await client.PostAsJsonAsync(
            "/api/auth/refresh", new RefreshRequest(refreshToken));
        reuse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        using var authenticated = new HttpRequestMessage(HttpMethod.Get, "/api/quotes");
        authenticated.Headers.Authorization = new("Bearer", rotatedAccessToken);
        using var authenticatedResponse = await client.SendAsync(authenticated);

        using var logout = await client.PostAsJsonAsync(
            "/api/auth/logout", new RefreshRequest(rotatedRefreshToken));

        var secrets = new[]
        {
            password,
            "WrongSecret987!",
            accessToken,
            rotatedAccessToken,
            refreshToken,
            rotatedRefreshToken,
            HashToken(refreshToken),
            HashToken(rotatedRefreshToken),
        };

        sink.Events.Should().NotBeEmpty();
        sink.Events.Should().Contain(e => e.MessageTemplate.Text.StartsWith("Refresh token reuse detected"));
        foreach (var logEvent in sink.Events)
        {
            var text = Flatten(logEvent);
            foreach (var secret in secrets)
                text.Should().NotContain(secret, "log events must never contain credentials or tokens");
        }
    }

    private static HttpClient CreateClient(
        TestWebApplicationFactory factory,
        InMemorySink sink,
        Action<IServiceCollection>? configureServices = null,
        string? environment = null)
    {
        var configured = factory.WithWebHostBuilder(builder =>
        {
            if (environment is not null)
                builder.UseEnvironment(environment);

            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<ILogEventSink>(sink);
                configureServices?.Invoke(services);
            });
        });

        return configured.CreateClient();
    }

    // Matches RefreshTokenService.HashToken: the stored hash must not be logged either.
    private static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string Flatten(LogEvent logEvent)
    {
        var builder = new StringBuilder(logEvent.RenderMessage(null));
        foreach (var property in logEvent.Properties)
            builder.Append(' ').Append(property.Key).Append('=').Append(property.Value);
        if (logEvent.Exception is not null)
            builder.Append(' ').Append(logEvent.Exception);
        return builder.ToString();
    }

    private static string? TraceIdOf(LogEvent logEvent) =>
        PropertyOf(logEvent, CorrelationMiddleware.TraceIdPropertyName);

    private static string? PropertyOf(LogEvent logEvent, string name) =>
        logEvent.Properties.TryGetValue(name, out var value) && value is ScalarValue scalar
            ? scalar.Value?.ToString()
            : null;

    private sealed class InMemorySink : ILogEventSink
    {
        private readonly ConcurrentQueue<LogEvent> _events = new();

        public IReadOnlyList<LogEvent> Events => _events.ToArray();

        public void Emit(LogEvent logEvent) => _events.Enqueue(logEvent);

        public LogEvent Single(string sourceContext, string messageTemplate) =>
            Events.Should().ContainSingle(e =>
                PropertyOf(e, "SourceContext") == sourceContext &&
                e.MessageTemplate.Text == messageTemplate).Subject;

        public LogEvent Summary(string path) =>
            Events.Should().ContainSingle(e =>
                PropertyOf(e, "SourceContext") == RequestLoggingSource &&
                PropertyOf(e, "RequestPath") == path).Subject;

        public LogEvent RepositoryNotFound(string quoteId) =>
            Events.Should().ContainSingle(e =>
                PropertyOf(e, "SourceContext") == QuoteRepositorySource &&
                PropertyOf(e, "QuoteId") == quoteId).Subject;
    }

    private sealed class ThrowingQuoteRepository : IQuoteRepository
    {
        public const string Message = "Simulated repository failure";

        public Task<IReadOnlyList<Quote>> GetPageAsync(int page, int size, CancellationToken cancellationToken) =>
            throw new InvalidOperationException(Message);

        public Task<Quote?> GetByIdAsync(int id, CancellationToken cancellationToken) =>
            throw new InvalidOperationException(Message);

        public Task<Quote> AddAsync(Quote quote, CancellationToken cancellationToken) =>
            throw new InvalidOperationException(Message);

        public Task<Quote> AddAsync(Quote quote, Func<Quote, QuotesApi.Messaging.OutboxMessage>? createEvent, CancellationToken cancellationToken) =>
            throw new InvalidOperationException(Message);

        public Task<bool> DeleteAsync(int id, CancellationToken cancellationToken) =>
            throw new InvalidOperationException(Message);
    }
}
