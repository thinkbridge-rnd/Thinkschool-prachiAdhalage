using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenTelemetry.Trace;
using QuotesApi.Auth;
using QuotesApi.Data;
using QuotesApi.Diagnostics;
using QuotesApi.Models;
using QuotesApi.Recommendations;
using Serilog.Core;
using Serilog.Events;

namespace QuotesApi.Tests;

/// <summary>
/// End-to-end OpenTelemetry checks through the real pipeline and SQL Server.
/// Spans are captured with the OpenTelemetry InMemory exporter added to the
/// app's own TracerProvider; log events with an ILogEventSink (as in Piece 2).
/// </summary>
[Collection(SqlServerFixture.CollectionName)]
public class TracingIntegrationTests
{
    private const string AspNetCoreSource = "Microsoft.AspNetCore";
    private const string HttpClientSource = "System.Net.Http";
    private const string OutboundTestPath = "/__test/outbound";

    [Fact]
    public async Task Request_CreatesServerSpan_WithRouteAndStatusCode()
    {
        var capture = new Capture();
        await using var factory = new TestWebApplicationFactory();
        using var client = CreateClient(factory, capture);

        using var response = await client.GetAsync("/api/quotes/987654");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var server = await capture.ServerSpanAsync("/api/quotes/987654");
        server.Kind.Should().Be(ActivityKind.Server);
        server.Parent.Should().BeNull();
        server.ParentSpanId.Should().Be(default(ActivitySpanId));
        server.GetTagItem("http.route").Should().Be("/api/quotes/{id:int}");
        server.GetTagItem("http.request.method").Should().Be("GET");
        server.GetTagItem("http.response.status_code").Should().Be(404);
    }

    [Fact]
    public async Task EfCoreQuery_InDevelopment_IsNestedDbSpanWithSanitizedSqlText()
    {
        var capture = new Capture();
        await using var factory = new TestWebApplicationFactory(); // Development
        using var client = CreateClient(factory, capture);

        using var response = await client.GetAsync("/api/quotes/987655");

        var server = await capture.ServerSpanAsync("/api/quotes/987655");
        var dbSpans = capture.DbSpansIn(server);
        dbSpans.Should().NotBeEmpty();
        dbSpans.Should().OnlyContain(span =>
            span.Kind == ActivityKind.Client && span.ParentSpanId == server.SpanId);

        var select = dbSpans.Should().Contain(span => QueryText(span) != null).Subject;
        QueryText(select).Should().Contain("SELECT");
        // Parameter values are never recorded: the id is a SQL parameter.
        QueryText(select).Should().NotContain("987655");
        select.TagObjects.Should().NotContain(tag => tag.Key.StartsWith("db.query.parameter"));
    }

    [Fact]
    public async Task EfCoreQuery_OutsideDevelopment_HasDbSpanButNoSqlText()
    {
        var capture = new Capture();
        await using var factory = new TestWebApplicationFactory();
        using var client = CreateClient(factory, capture, environment: "Production");

        using var response = await client.GetAsync("/api/quotes/987656");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var server = await capture.ServerSpanAsync("/api/quotes/987656");
        var dbSpans = capture.DbSpansIn(server);
        dbSpans.Should().NotBeEmpty("EF spans are still produced outside Development");
        dbSpans.Should().OnlyContain(span => QueryText(span) == null);
    }

    [Fact]
    public async Task Logs_ShareTraceIdWithServerSpan_PropertyAndSerilogBuiltIn()
    {
        var capture = new Capture();
        await using var factory = new TestWebApplicationFactory();
        using var client = CreateClient(factory, capture);

        using var response = await client.GetAsync("/api/quotes/987657");

        var server = await capture.ServerSpanAsync("/api/quotes/987657");
        var traceId = server.TraceId.ToHexString();
        var warning = capture.RepositoryNotFound("987657");
        var summary = capture.RequestSummary("/api/quotes/987657");

        foreach (var logEvent in new[] { warning, summary })
        {
            PropertyOf(logEvent, CorrelationMiddleware.TraceIdPropertyName).Should().Be(traceId);
            logEvent.TraceId!.Value.ToHexString().Should().Be(traceId);
        }

        // The repository warning was written inside the server span.
        warning.SpanId!.Value.Should().Be(server.SpanId);
    }

    [Fact]
    public async Task UnhandledException_ProblemDetailsTraceId_MatchesSpanAndErrorLog()
    {
        var capture = new Capture();
        await using var factory = new TestWebApplicationFactory();
        using var client = CreateClient(factory, capture, services =>
        {
            services.RemoveAll<IQuoteRepository>();
            services.AddScoped<IQuoteRepository, ThrowingQuoteRepository>();
        });

        using var response = await client.GetAsync("/api/quotes/1");

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        var problemTraceId = (await response.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("traceId").GetString();

        var server = await capture.ServerSpanAsync("/api/quotes/1");
        server.TraceId.ToHexString().Should().Be(problemTraceId);
        server.Status.Should().Be(ActivityStatusCode.Error);
        server.Events.Should().Contain(e => e.Name == "exception");

        var errorLog = capture.Logs.Single(e =>
            PropertyOf(e, "SourceContext") == "QuotesApi.ExceptionMiddleware");
        PropertyOf(errorLog, CorrelationMiddleware.TraceIdPropertyName).Should().Be(problemTraceId);
    }

    [Fact]
    public async Task IncomingTraceparent_IsContinued_ByServerSpanAndLogs()
    {
        var capture = new Capture();
        await using var factory = new TestWebApplicationFactory();
        using var client = CreateClient(factory, capture);
        var callerTraceId = ActivityTraceId.CreateRandom();
        var callerSpanId = ActivitySpanId.CreateRandom();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/quotes/987658");
        request.Headers.Add("traceparent", $"00-{callerTraceId.ToHexString()}-{callerSpanId.ToHexString()}-01");
        using var response = await client.SendAsync(request);

        var server = await capture.ServerSpanAsync("/api/quotes/987658");
        server.TraceId.Should().Be(callerTraceId);
        server.ParentSpanId.Should().Be(callerSpanId);
        PropertyOf(capture.RepositoryNotFound("987658"), CorrelationMiddleware.TraceIdPropertyName)
            .Should().Be(callerTraceId.ToHexString());
    }

    [Fact]
    public async Task ConcurrentRequests_EachGetOwnTrace_AndLogsMatchTheirOwnTrace()
    {
        const int requestCount = 15;
        var capture = new Capture();
        await using var factory = new TestWebApplicationFactory();
        using var client = CreateClient(factory, capture);
        var ids = Enumerable.Range(600_001, requestCount).ToArray();

        var responses = await Task.WhenAll(ids.Select(id => client.GetAsync($"/api/quotes/{id}")));
        foreach (var response in responses)
            response.Dispose();

        var traceIds = new HashSet<ActivityTraceId>();
        foreach (var id in ids)
        {
            var server = await capture.ServerSpanAsync($"/api/quotes/{id}");
            traceIds.Add(server.TraceId);
            PropertyOf(capture.RepositoryNotFound(id.ToString()), CorrelationMiddleware.TraceIdPropertyName)
                .Should().Be(server.TraceId.ToHexString(), "quote {0}'s log must belong to its own trace", id);
            capture.DbSpansIn(server).Should().NotBeEmpty();
        }
        traceIds.Should().HaveCount(requestCount);
    }

    [Fact]
    public async Task LoginRefreshAndReuse_ProduceCustomSpansNestedUnderServerSpans()
    {
        var capture = new Capture();
        await using var factory = new TestWebApplicationFactory();
        using var client = CreateClient(factory, capture);

        var refreshToken = await LoginAsync(client);
        using var refresh = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(refreshToken));
        refresh.StatusCode.Should().Be(HttpStatusCode.OK);
        using var reuse = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(refreshToken));
        reuse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var loginServer = await capture.ServerSpanAsync("/api/auth/login");
        var authenticate = capture.CustomSpansIn(loginServer).Should().ContainSingle().Subject;
        authenticate.OperationName.Should().Be(QuotesTelemetry.Spans.AuthAuthenticate);
        authenticate.ParentSpanId.Should().Be(loginServer.SpanId);
        authenticate.GetTagItem(QuotesTelemetry.Tags.AuthOutcome).Should().Be("success");
        // The user lookup is an EF span nested under the custom span.
        capture.DbSpansIn(loginServer).Should().Contain(span => span.ParentSpanId == authenticate.SpanId);

        var refreshServers = await capture.ServerSpansAsync("/api/auth/refresh", expected: 2);
        var outcomes = refreshServers
            .Select(server => capture.CustomSpansIn(server).Should().ContainSingle().Subject)
            .Select(span =>
            {
                span.OperationName.Should().Be(QuotesTelemetry.Spans.RefreshTokenRotate);
                return span.GetTagItem(QuotesTelemetry.Tags.RefreshTokenOutcome);
            });
        outcomes.Should().BeEquivalentTo(new[] { "rotated", "reuse_detected" });
    }

    [Theory]
    [InlineData("owner-1", HttpStatusCode.NoContent, "deleted")]
    [InlineData("someone-else", HttpStatusCode.Forbidden, "forbidden")]
    public async Task DeleteQuote_CreatesQuoteDeleteSpan_WithIdAndOutcome(
        string callerId, HttpStatusCode expectedStatus, string expectedOutcome)
    {
        var capture = new Capture();
        await using var factory = new TestWebApplicationFactory(useTestAuthentication: true);
        using var client = CreateClient(factory, capture);
        int quoteId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
            quoteId = (await IntegrationTestData.AddQuoteAsync(db, ownerId: "owner-1")).Id;
        }

        using var request = new HttpRequestMessage(HttpMethod.Delete, $"/api/quotes/{quoteId}");
        new TestIdentity(callerId).ApplyTo(request.Headers);
        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(expectedStatus);
        var server = await capture.ServerSpanAsync($"/api/quotes/{quoteId}");
        var span = capture.CustomSpansIn(server).Should().ContainSingle().Subject;
        span.OperationName.Should().Be(QuotesTelemetry.Spans.QuoteDelete);
        span.ParentSpanId.Should().Be(server.SpanId);
        span.GetTagItem(QuotesTelemetry.Tags.QuoteId).Should().Be(quoteId);
        span.GetTagItem(QuotesTelemetry.Tags.QuoteDeleteOutcome).Should().Be(expectedOutcome);
    }

    [Fact]
    public async Task Recommendations_NestEfAndHttpClientSpans_UnderComputeRecommendationsSpan()
    {
        await using var stub = new StubHttpServer(
            """{"id":1,"quote":"Stay curious.","author":"External Author"}""",
            "application/json");
        var capture = new Capture();
        await using var factory = new TestWebApplicationFactory(useTestAuthentication: true);
        using var client = CreateClient(factory, capture, services =>
            services.AddHttpClient<QuoteRecommendationClient>(http =>
                http.BaseAddress = new Uri(stub.Url + "/")));
        int quoteId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
            quoteId = (await IntegrationTestData.AddQuoteAsync(db)).Id;
            await IntegrationTestData.AddQuoteAsync(db);
        }

        var path = $"/api/quotes/{quoteId}/recommendations";
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        new TestIdentity("user-42").ApplyTo(request.Headers);
        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("sameAuthor").GetArrayLength().Should().BeGreaterThan(0);
        body.GetProperty("external").GetProperty("author").GetString().Should().Be("External Author");

        var server = await capture.ServerSpanAsync(path);
        server.GetTagItem("http.route").Should().Be("/api/quotes/{id:int}/recommendations");

        var custom = capture.CustomSpansIn(server).Should().ContainSingle().Subject;
        custom.OperationName.Should().Be(QuotesTelemetry.Spans.ComputeRecommendations);
        custom.ParentSpanId.Should().Be(server.SpanId);
        custom.GetTagItem(QuotesTelemetry.Tags.UserId).Should().Be("user-42");
        custom.GetTagItem(QuotesTelemetry.Tags.QuoteId).Should().Be(quoteId);
        custom.GetTagItem(QuotesTelemetry.Tags.RecommendationExternal).Should().Be("ok");

        capture.DbSpansIn(server).Should().Contain(span => span.ParentSpanId == custom.SpanId);

        var outbound = await capture.WaitForAsync(() => capture.Spans.SingleOrDefault(span =>
            span.Source.Name == HttpClientSource && span.TraceId == server.TraceId));
        outbound.Kind.Should().Be(ActivityKind.Client);
        outbound.ParentSpanId.Should().Be(custom.SpanId);
        outbound.GetTagItem("http.response.status_code").Should().Be(200);
    }

    [Fact]
    public async Task OutboundHttpClientCall_IsNestedClientSpan_AndPropagatesTraceparent()
    {
        await using var stub = new StubHttpServer();
        var capture = new Capture();
        await using var factory = new TestWebApplicationFactory();
        using var client = CreateClient(factory, capture, outboundTarget: stub.Url + "?apiKey=super-secret-value");

        using var response = await client.GetAsync(OutboundTestPath);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var server = await capture.ServerSpanAsync(OutboundTestPath);
        var outbound = await capture.WaitForAsync(() => capture.Spans.SingleOrDefault(span =>
            span.Source.Name == HttpClientSource && span.TraceId == server.TraceId));

        outbound.Kind.Should().Be(ActivityKind.Client);
        outbound.ParentSpanId.Should().Be(server.SpanId);
        outbound.GetTagItem("http.response.status_code").Should().Be(200);
        // Query string values are redacted by the instrumentation.
        Flatten(outbound).Should().NotContain("super-secret-value");

        // The downstream service received the same trace id in traceparent.
        var traceparent = await stub.ReceivedTraceparent.Task.WaitAsync(TimeSpan.FromSeconds(10));
        traceparent.Should().StartWith($"00-{server.TraceId.ToHexString()}-{outbound.SpanId.ToHexString()}-");
    }

    [Fact]
    public async Task AuthFlow_DoesNotPutPasswordsTokensOrHashesIntoSpans()
    {
        const string password = "TestPassword123!";
        var capture = new Capture();
        await using var factory = new TestWebApplicationFactory();
        using var client = CreateClient(factory, capture);

        using var badLogin = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest("test@example.com", "WrongSecret987!"));
        using var login = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest("test@example.com", password));
        var body = await login.Content.ReadFromJsonAsync<JsonElement>();
        var accessToken = body.GetProperty("access_token").GetString()!;
        var refreshToken = body.GetProperty("refresh_token").GetString()!;
        using var refresh = await client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(refreshToken));
        var rotated = (await refresh.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("refresh_token").GetString()!;

        using var authenticated = new HttpRequestMessage(HttpMethod.Get, "/api/quotes");
        authenticated.Headers.Authorization = new("Bearer", accessToken);
        using var authenticatedResponse = await client.SendAsync(authenticated);
        using var logout = await client.PostAsJsonAsync("/api/auth/logout", new RefreshRequest(rotated));

        await capture.ServerSpansAsync("/api/auth/logout", expected: 1);
        var secrets = new[]
        {
            password, "WrongSecret987!", "test@example.com", accessToken, refreshToken, rotated,
            HashToken(refreshToken), HashToken(rotated)
        };

        capture.Spans.Should().NotBeEmpty();
        foreach (var span in capture.Spans)
        {
            var text = Flatten(span);
            foreach (var secret in secrets)
                text.Should().NotContain(secret, "span {0} must not expose credentials or tokens", span.DisplayName);
        }
    }

    private static async Task<string> LoginAsync(HttpClient client)
    {
        using var login = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest("test@example.com", "TestPassword123!"));
        login.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await login.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("refresh_token").GetString()!;
    }

    private static HttpClient CreateClient(
        TestWebApplicationFactory factory,
        Capture capture,
        Action<IServiceCollection>? configureServices = null,
        string? environment = null,
        string? outboundTarget = null)
    {
        var configured = factory.WithWebHostBuilder(builder =>
        {
            if (environment is not null)
                builder.UseEnvironment(environment);

            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<ILogEventSink>(capture);
                services.ConfigureOpenTelemetryTracerProvider(tracing =>
                    tracing.AddInMemoryExporter(capture.SpanStore));

                if (outboundTarget is not null)
                {
                    // Test-only endpoint that makes a raw HttpClient call to an
                    // arbitrary target inside a request.
                    services.AddSingleton<IStartupFilter>(new OutboundCallStartupFilter(outboundTarget));
                }

                configureServices?.Invoke(services);
            });
        });

        return configured.CreateClient();
    }

    private static string? QueryText(Activity span) =>
        (span.GetTagItem("db.query.text") ?? span.GetTagItem("db.statement")) as string;

    private static string Flatten(Activity span)
    {
        var builder = new StringBuilder(span.DisplayName).Append(' ').Append(span.StatusDescription);
        foreach (var tag in span.TagObjects)
            builder.Append(' ').Append(tag.Key).Append('=').Append(tag.Value);
        foreach (var spanEvent in span.Events)
        {
            builder.Append(' ').Append(spanEvent.Name);
            foreach (var tag in spanEvent.Tags)
                builder.Append(' ').Append(tag.Key).Append('=').Append(tag.Value);
        }
        return builder.ToString();
    }

    private static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string? PropertyOf(LogEvent logEvent, string name) =>
        logEvent.Properties.TryGetValue(name, out var value) && value is ScalarValue scalar
            ? scalar.Value?.ToString()
            : null;

    /// <summary>Thread-safe store for finished spans plus a Serilog sink for logs.</summary>
    private sealed class Capture : ILogEventSink
    {
        private readonly ConcurrentQueue<LogEvent> _logs = new();

        public LockedCollection<Activity> SpanStore { get; } = new();

        public IReadOnlyList<Activity> Spans => SpanStore.Snapshot();

        public IReadOnlyList<LogEvent> Logs => _logs.ToArray();

        public void Emit(LogEvent logEvent) => _logs.Enqueue(logEvent);

        // The server span is exported when the request finishes, which can be
        // just after the client already received the response: poll briefly.
        public Task<Activity> ServerSpanAsync(string path) =>
            WaitForAsync(() => Spans.SingleOrDefault(span =>
                span.Source.Name == AspNetCoreSource && span.GetTagItem("url.path") as string == path));

        public async Task<IReadOnlyList<Activity>> ServerSpansAsync(string path, int expected)
        {
            IReadOnlyList<Activity> found = [];
            await WaitForAsync(() =>
            {
                found = Spans.Where(span =>
                    span.Source.Name == AspNetCoreSource && span.GetTagItem("url.path") as string == path).ToList();
                return found.Count >= expected ? found[0] : null;
            });
            found.Should().HaveCount(expected);
            return found;
        }

        public IReadOnlyList<Activity> DbSpansIn(Activity server) =>
            Spans.Where(span => span.TraceId == server.TraceId &&
                span.TagObjects.Any(tag => tag.Key.StartsWith("db.system"))).ToList();

        public IReadOnlyList<Activity> CustomSpansIn(Activity server) =>
            Spans.Where(span => span.TraceId == server.TraceId &&
                span.Source.Name == QuotesTelemetry.ActivitySourceName).ToList();

        public LogEvent RepositoryNotFound(string quoteId) =>
            Logs.Should().ContainSingle(e =>
                PropertyOf(e, "SourceContext") == "QuotesApi.QuoteRepository" &&
                PropertyOf(e, "QuoteId") == quoteId).Subject;

        public LogEvent RequestSummary(string path) =>
            Logs.Should().ContainSingle(e =>
                PropertyOf(e, "SourceContext") == "Serilog.AspNetCore.RequestLoggingMiddleware" &&
                PropertyOf(e, "RequestPath") == path).Subject;

        public async Task<T> WaitForAsync<T>(Func<T?> probe) where T : class
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (true)
            {
                var result = probe();
                if (result is not null)
                    return result;
                if (DateTime.UtcNow > deadline)
                    throw new TimeoutException("Expected span was not exported within 10 seconds.");
                await Task.Delay(25);
            }
        }
    }

    private sealed class LockedCollection<T> : ICollection<T>
    {
        private readonly List<T> _items = new();
        private readonly object _gate = new();

        public int Count { get { lock (_gate) return _items.Count; } }
        public bool IsReadOnly => false;
        public void Add(T item) { lock (_gate) _items.Add(item); }
        public void Clear() { lock (_gate) _items.Clear(); }
        public bool Contains(T item) { lock (_gate) return _items.Contains(item); }
        public void CopyTo(T[] array, int arrayIndex) { lock (_gate) _items.CopyTo(array, arrayIndex); }
        public bool Remove(T item) { lock (_gate) return _items.Remove(item); }
        public IReadOnlyList<T> Snapshot() { lock (_gate) return _items.ToArray(); }
        public IEnumerator<T> GetEnumerator() => Snapshot().GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed class OutboundCallStartupFilter(string target) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Map(OutboundTestPath, branch => branch.Run(async context =>
            {
                // A real SocketsHttpHandler so System.Net.Http emits its client span.
                using var httpClient = new HttpClient();
                var body = await httpClient.GetStringAsync(target, context.RequestAborted);
                await context.Response.WriteAsync(body, context.RequestAborted);
            }));
            next(app);
        };
    }

    /// <summary>Minimal HTTP/1.1 responder on loopback that records the traceparent header.</summary>
    private sealed class StubHttpServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;

        private readonly byte[] _response;

        public StubHttpServer(string body = "ok", string contentType = "text/plain")
        {
            var bodyBytes = Encoding.UTF8.GetBytes(body);
            _response = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 200 OK\r\nContent-Type: {contentType}\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n")
                .Concat(bodyBytes).ToArray();

            _listener.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/downstream";
            _loop = Task.Run(AcceptLoopAsync);
        }

        public string Url { get; }

        public TaskCompletionSource<string> ReceivedTraceparent { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private async Task AcceptLoopAsync()
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    using var socket = await _listener.AcceptTcpClientAsync(_stop.Token);
                    await using var stream = socket.GetStream();
                    var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                    string? line;
                    while (!string.IsNullOrEmpty(line = await reader.ReadLineAsync(_stop.Token)))
                    {
                        if (line.StartsWith("traceparent:", StringComparison.OrdinalIgnoreCase))
                            ReceivedTraceparent.TrySetResult(line["traceparent:".Length..].Trim());
                    }
                    ReceivedTraceparent.TrySetResult(string.Empty);

                    await stream.WriteAsync(_response, _stop.Token);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            _listener.Stop();
            try { await _loop; } catch (Exception) { }
            _stop.Dispose();
        }
    }

    private sealed class ThrowingQuoteRepository : IQuoteRepository
    {
        public Task<IReadOnlyList<Quote>> GetPageAsync(int page, int size, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Simulated repository failure");

        public Task<Quote?> GetByIdAsync(int id, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Simulated repository failure");

        public Task<Quote> AddAsync(Quote quote, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Simulated repository failure");

        public Task<Quote> AddAsync(Quote quote, Func<Quote, QuotesApi.Messaging.OutboxMessage>? createEvent, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Simulated repository failure");

        public Task<bool> DeleteAsync(int id, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Simulated repository failure");
    }
}
