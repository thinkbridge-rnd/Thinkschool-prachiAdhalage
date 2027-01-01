using System.Collections.Concurrent;
using System.Net;
using System.Text;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Polly;
using Polly.CircuitBreaker;
using Polly.RateLimiting;
using Polly.Timeout;
using QuotesApi.Resilience;
using Xunit.Abstractions;

namespace Quotes.Tests.Unit.Resilience;

/// <summary>
/// Exercises the real "my-service" resilience pipeline end to end, with the
/// network replaced by a scripted in-memory handler. Delays are shrunk via
/// configuration so the suite stays fast; the production defaults are
/// asserted separately.
/// </summary>
public sealed class ExternalServiceResilienceTests(ITestOutputHelper output)
{
    private const string Url = "http://my-service.test/api/thing";

    // ---- 1. Transient failure followed by success ------------------------

    [Fact]
    public async Task TransientFailures_ThenSuccess_ReturnsResult_AndLogsEachRetry()
    {
        // Downstream returns HTTP 503 twice (transient), then HTTP 200 OK.
        var handler = new ScriptedHandler(
            _ => Respond(HttpStatusCode.ServiceUnavailable),
            _ => Respond(HttpStatusCode.ServiceUnavailable),
            _ => Json("""{"text":"ok"}"""));
        // Use the PRODUCTION backoff (1 s base, 30 s cap) so the logged delays
        // are the real ones, not the 1 ms values the other tests use for speed.
        using var sut = Build(handler,
            ("HttpResilience:RetryBaseDelay", "00:00:01"),
            ("HttpResilience:RetryMaxDelay", "00:00:30"));

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var result = await sut.Client.GetJsonAsync<Payload>(Url);
        stopwatch.Stop();

        // Print the retry logs written by the pipeline's OnRetry callback.
        foreach (var log in sut.Logs.RetryLogs)
            output.WriteLine($"[WRN] {ExternalServiceResilience.LoggerCategory}: {log}");
        output.WriteLine($"Downstream calls: {handler.Calls}, final status: 200 OK, result: {result?.Text}");
        output.WriteLine($"Sum of logged retry delays: {sut.Logs.RetryDelaysMs.Sum()} ms, " +
                         $"measured elapsed: {stopwatch.ElapsedMilliseconds} ms");

        result!.Text.Should().Be("ok");
        handler.Calls.Should().Be(3, "1 initial attempt + 2 retries");
        sut.Logs.RetryLogs.Should().HaveCount(2);
        sut.Logs.RetryLogs[0].Should().Contain("retry 1 of 3").And.Contain("HTTP 503");
        sut.Logs.RetryLogs[1].Should().Contain("retry 2 of 3").And.Contain("HTTP 503");

        // Unit check: the logged values are milliseconds. They are capped at
        // 30 000 ms, and the call really waited (about) their sum on the clock.
        sut.Logs.RetryDelaysMs.Should().OnlyContain(ms => ms > 0 && ms <= 30_000);
        stopwatch.ElapsedMilliseconds.Should()
            .BeGreaterThanOrEqualTo((long)(sut.Logs.RetryDelaysMs.Sum() * 0.9));
    }

    // ---- 2. Retry count + exponential backoff configuration ---------------

    [Fact]
    public void RetryOptions_UseDefaults_ThreeRetries_ExponentialBackoff_WithJitter()
    {
        var settings = new HttpResilienceSettings();
        var retry = ExternalServiceResilience.CreateRetryOptions(settings, NullLogger.Instance);

        retry.MaxRetryAttempts.Should().Be(3);
        retry.BackoffType.Should().Be(DelayBackoffType.Exponential);
        retry.UseJitter.Should().BeTrue();
        retry.Delay.Should().Be(TimeSpan.FromSeconds(1));
        retry.MaxDelay.Should().Be(TimeSpan.FromSeconds(30));

        var breaker = ExternalServiceResilience.CreateCircuitBreakerOptions(settings, NullLogger.Instance);
        breaker.FailureRatio.Should().Be(0.5);
        breaker.SamplingDuration.Should().Be(TimeSpan.FromSeconds(30));

        settings.AttemptTimeout.Should().Be(TimeSpan.FromSeconds(10));

        // Day 22
        settings.TotalTimeout.Should().Be(TimeSpan.FromSeconds(30));
        var bulkhead = ExternalServiceResilience.CreateBulkheadOptions(settings, NullLogger.Instance);
        bulkhead.DefaultRateLimiterOptions.PermitLimit.Should().Be(10);
        bulkhead.DefaultRateLimiterOptions.QueueLimit.Should().Be(5);
    }

    [Fact]
    public async Task Retries_MakeThreeBackedOffAttempts_WithDelaysCappedByMaxDelay()
    {
        // Jitter randomises each exponential step, so individual delays are not
        // strictly increasing; assert that every retry waited (> 0) and that
        // the MaxDelay cap is honoured.
        var handler = new ScriptedHandler(_ => Respond(HttpStatusCode.ServiceUnavailable));
        using var sut = Build(handler, ("HttpResilience:RetryBaseDelay", "00:00:00.020"),
                                      ("HttpResilience:RetryMaxDelay", "00:00:01"));

        await sut.Invoking(s => s.Client.GetJsonAsync<Payload>(Url))
            .Should().ThrowAsync<HttpRequestException>();

        handler.Calls.Should().Be(4, "1 initial attempt + 3 retries");
        sut.Logs.RetryDelaysMs.Should().HaveCount(3)
            .And.OnlyContain(ms => ms > 0 && ms <= 1000);
    }

    [Fact]
    public async Task NonTransientStatus_IsNotRetried()
    {
        var handler = new ScriptedHandler(_ => Respond(HttpStatusCode.BadRequest));
        using var sut = Build(handler);

        var act = () => sut.Client.GetJsonAsync<Payload>(Url);

        (await act.Should().ThrowAsync<HttpRequestException>())
            .Which.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        handler.Calls.Should().Be(1);
        sut.Logs.RetryLogs.Should().BeEmpty();
    }

    [Fact]
    public async Task Post_IsNotRetried_EvenOnTransientFailure()
    {
        var handler = new ScriptedHandler(_ => Respond(HttpStatusCode.ServiceUnavailable));
        using var sut = Build(handler);
        var http = sut.Factory.CreateClient(ExternalServiceResilience.ClientName);

        using var response = await http.PostAsync(Url, new StringContent("{}"));

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        handler.Calls.Should().Be(1, "POST is not idempotent, so it must not be replayed");
        sut.Logs.RetryLogs.Should().BeEmpty();
    }

    // ---- 3. Circuit breaker ----------------------------------------------

    [Fact]
    public async Task CircuitBreaker_OpensAfterFailureRatio_AndThenFailsFast()
    {
        var handler = new ScriptedHandler(_ => Respond(HttpStatusCode.InternalServerError));
        using var sut = Build(handler,
            ("HttpResilience:CircuitBreakerMinimumThroughput", "2"),
            ("HttpResilience:CircuitBreakerBreakDuration", "00:00:30"));

        // Two failed attempts (100% >= 50%) trip the breaker; the third
        // attempt is rejected by the open circuit and not retried further.
        await sut.Invoking(s => s.Client.GetJsonAsync<Payload>(Url))
            .Should().ThrowAsync<BrokenCircuitException>();
        handler.Calls.Should().Be(2);
        sut.Logs.Messages.Should().Contain(m => m.Contains("Circuit breaker for my-service OPENED"));

        // While open, calls fail fast without reaching the downstream service.
        await sut.Invoking(s => s.Client.GetJsonAsync<Payload>(Url))
            .Should().ThrowAsync<BrokenCircuitException>();
        handler.Calls.Should().Be(2);
    }

    // Day 22: sustained failure opens the circuit; after the break duration a
    // single trial call (half-open) succeeds and the circuit closes again.
    [Fact]
    public async Task CircuitBreaker_OpensUnderSustainedFailure_ThenHalfOpens_AndRecovers()
    {
        var dependencyHealthy = false;
        var handler = ScriptedHandler.Async(_ => Task.FromResult(dependencyHealthy
            ? Json("""{"text":"ok"}""")
            : Respond(HttpStatusCode.InternalServerError)));
        using var sut = Build(handler,
            ("HttpResilience:CircuitBreakerMinimumThroughput", "2"),
            ("HttpResilience:CircuitBreakerBreakDuration", "00:00:00.500"));

        // 1. Sustained failure: the breaker opens.
        await sut.Invoking(s => s.Client.GetJsonAsync<Payload>(Url))
            .Should().ThrowAsync<BrokenCircuitException>();
        var callsWhenOpened = handler.Calls;

        // 2. Open: calls fail fast and never reach the dependency.
        await sut.Invoking(s => s.Client.GetJsonAsync<Payload>(Url))
            .Should().ThrowAsync<BrokenCircuitException>();
        handler.Calls.Should().Be(callsWhenOpened);

        // 3. The dependency recovers. After the break duration the next call is
        //    the half-open trial; it succeeds, so the circuit closes.
        dependencyHealthy = true;
        await Task.Delay(TimeSpan.FromMilliseconds(700));
        var result = await sut.Client.GetJsonAsync<Payload>(Url);

        var breakerLogs = sut.Logs.Messages.Where(m => m.StartsWith("Circuit breaker")).ToList();
        breakerLogs.ForEach(output.WriteLine);

        result!.Text.Should().Be("ok");
        handler.Calls.Should().Be(callsWhenOpened + 1, "exactly one trial request in half-open");
        breakerLogs.Should().Equal(
            "Circuit breaker for my-service OPENED for 500 ms",
            "Circuit breaker for my-service half-open: sending trial request",
            "Circuit breaker for my-service closed");
    }

    // ---- Day 22: Bulkhead --------------------------------------------------

    [Fact]
    public async Task Bulkhead_RejectsCallsBeyondConcurrencyAndQueue_WithoutCallingTheDependency()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var handler = ScriptedHandler.Async(async _ =>
        {
            await release.Task;
            return Json("""{"text":"ok"}""");
        });
        using var sut = Build(handler,
            ("HttpResilience:BulkheadMaxConcurrency", "2"),
            ("HttpResilience:BulkheadQueueLimit", "1"));

        // 2 calls run (blocked in the dependency), 1 waits in the queue.
        var accepted = Enumerable.Range(0, 3)
            .Select(_ => sut.Client.GetJsonAsync<Payload>(Url))
            .ToList();
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (handler.Calls < 2 && DateTime.UtcNow < deadline)
            await Task.Delay(10);

        // The 4th call finds no free slot and no queue space: rejected at once.
        await sut.Invoking(s => s.Client.GetJsonAsync<Payload>(Url))
            .Should().ThrowAsync<RateLimiterRejectedException>();
        sut.Logs.Messages.Should().Contain(m => m.Contains("Bulkhead for my-service rejected a call"));

        release.SetResult();
        var results = await Task.WhenAll(accepted);

        results.Should().OnlyContain(r => r!.Text == "ok");
        handler.Calls.Should().Be(3, "the queued call ran once a slot was free; the rejected one never did");
    }

    // ---- 4. Timeout ------------------------------------------------------

    [Fact]
    public async Task SlowResponse_TimesOutEachAttempt_AndPropagatesTimeoutRejected()
    {
        var handler = ScriptedHandler.Async(async ct =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), ct); // honours the timeout's cancellation
            return Respond(HttpStatusCode.OK);
        });
        using var sut = Build(handler, ("HttpResilience:AttemptTimeout", "00:00:00.100"));

        var started = DateTime.UtcNow;
        await sut.Invoking(s => s.Client.GetJsonAsync<Payload>(Url))
            .Should().ThrowAsync<TimeoutRejectedException>();

        (DateTime.UtcNow - started).Should().BeLessThan(TimeSpan.FromSeconds(10));
        handler.Calls.Should().Be(4, "timeouts are transient, so each one is retried");
        sut.Logs.RetryLogs.Should().HaveCount(3)
            .And.OnlyContain(m => m.Contains(nameof(TimeoutRejectedException)));
    }

    // ---- 5. Failure propagation after retries are exhausted ---------------

    [Fact]
    public async Task RetriesExhausted_PropagatesFailure_AndLogsError()
    {
        var handler = new ScriptedHandler(_ => Respond(HttpStatusCode.ServiceUnavailable));
        using var sut = Build(handler);

        var act = () => sut.Client.GetJsonAsync<Payload>(Url);

        (await act.Should().ThrowAsync<HttpRequestException>())
            .Which.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        handler.Calls.Should().Be(4);
        sut.Logs.RetryLogs.Should().HaveCount(3);
        sut.Logs.Entries.Should().Contain(e =>
            e.Level == LogLevel.Error && e.Message.Contains("failed after resilience handling"));
    }

    [Fact]
    public async Task NetworkException_IsRetried_ThenRethrown()
    {
        var handler = new ScriptedHandler(_ => throw new HttpRequestException("connection refused"));
        using var sut = Build(handler);

        await sut.Invoking(s => s.Client.GetJsonAsync<Payload>(Url))
            .Should().ThrowAsync<HttpRequestException>().WithMessage("connection refused");
        handler.Calls.Should().Be(4);
    }

    // ---- helpers ----------------------------------------------------------

    private sealed record Payload(string Text);

    private static HttpResponseMessage Respond(HttpStatusCode code) => new(code);

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json")
    };

    private static TestHost Build(ScriptedHandler handler, params (string Key, string Value)[] overrides)
    {
        var settings = new Dictionary<string, string?>
        {
            // Keep backoff tiny so tests run in milliseconds.
            ["HttpResilience:RetryBaseDelay"] = "00:00:00.001",
            ["HttpResilience:RetryMaxDelay"] = "00:00:00.010",
        };
        foreach (var (key, value) in overrides) settings[key] = value;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

        var logs = new CapturingLoggerProvider();
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(logs).SetMinimumLevel(LogLevel.Trace));
        services.AddExternalServiceClient(configuration)
            .ConfigurePrimaryHttpMessageHandler(() => handler);

        var provider = services.BuildServiceProvider();
        return new TestHost(provider, logs);
    }

    private sealed class TestHost(ServiceProvider provider, CapturingLoggerProvider logs) : IDisposable
    {
        public ExternalServiceClient Client { get; } = provider.GetRequiredService<ExternalServiceClient>();
        public IHttpClientFactory Factory { get; } = provider.GetRequiredService<IHttpClientFactory>();
        public CapturingLoggerProvider Logs { get; } = logs;
        public void Dispose() => provider.Dispose();
    }

    /// <summary>Returns scripted responses in order; the last one repeats.</summary>
    private sealed class ScriptedHandler : HttpMessageHandler
    {
        private readonly Func<CancellationToken, Task<HttpResponseMessage>>[] _steps;
        private int _calls;

        public ScriptedHandler(params Func<CancellationToken, HttpResponseMessage>[] steps)
            => _steps = steps.Select(s => (Func<CancellationToken, Task<HttpResponseMessage>>)(ct => Task.FromResult(s(ct)))).ToArray();

        private ScriptedHandler(Func<CancellationToken, Task<HttpResponseMessage>>[] steps) => _steps = steps;

        public static ScriptedHandler Async(Func<CancellationToken, Task<HttpResponseMessage>> step) => new([step]);

        public int Calls => Volatile.Read(ref _calls);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var index = Interlocked.Increment(ref _calls) - 1;
            return _steps[Math.Min(index, _steps.Length - 1)](ct);
        }
    }

    private sealed record LogEntry(string Category, LogLevel Level, string Message, IReadOnlyList<KeyValuePair<string, object?>> State);

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<LogEntry> _entries = new();

        public IReadOnlyList<LogEntry> Entries => _entries.ToList();
        public IReadOnlyList<string> Messages => Entries.Select(e => e.Message).ToList();

        public IReadOnlyList<string> RetryLogs => Entries
            .Where(e => e.Category == ExternalServiceResilience.LoggerCategory && e.Message.StartsWith("Retrying"))
            .Select(e => e.Message).ToList();

        public IReadOnlyList<double> RetryDelaysMs => Entries
            .Where(e => e.Category == ExternalServiceResilience.LoggerCategory && e.Message.StartsWith("Retrying"))
            .Select(e => Convert.ToDouble(e.State.First(kv => kv.Key == "RetryDelayMs").Value))
            .ToList();

        public ILogger CreateLogger(string categoryName) => new Logger(categoryName, _entries);
        public void Dispose() { }

        private sealed class Logger(string category, ConcurrentQueue<LogEntry> sink) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                var kvs = state as IReadOnlyList<KeyValuePair<string, object?>> ?? [];
                sink.Enqueue(new LogEntry(category, logLevel, formatter(state, exception), kvs));
            }
        }
    }
}
