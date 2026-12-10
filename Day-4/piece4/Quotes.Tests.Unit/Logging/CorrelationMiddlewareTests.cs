using System.Collections.Concurrent;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using QuotesApi;
using Serilog;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Logging;
using ILogger = Microsoft.Extensions.Logging.ILogger;

namespace Quotes.Tests.Unit.Logging;

public class CorrelationMiddlewareTests : IDisposable
{
    private readonly InMemorySink _sink = new();
    private readonly Serilog.Core.Logger _serilogLogger;
    private readonly SerilogLoggerFactory _loggerFactory;

    public CorrelationMiddlewareTests()
    {
        // Same enrichment as Program.cs: LogContext properties are attached to events.
        _serilogLogger = new LoggerConfiguration()
            .MinimumLevel.Verbose()
            .Enrich.FromLogContext()
            .WriteTo.Sink(_sink)
            .CreateLogger();
        _loggerFactory = new SerilogLoggerFactory(_serilogLogger);
    }

    public void Dispose()
    {
        _loggerFactory.Dispose();
        _serilogLogger.Dispose();
    }

    [Fact]
    public async Task InvokeAsync_DownstreamILoggerEvents_CarryRequestTraceId()
    {
        // ILogger<T> is the abstraction the application uses; it must still see the TraceId.
        var logger = _loggerFactory.CreateLogger<CorrelationMiddlewareTests>();
        var middleware = new CorrelationMiddleware(_ =>
        {
            logger.LogInformation("Downstream work for {QuoteId}", 42);
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(ContextWithTraceId("trace-downstream"));

        var logEvent = _sink.Events.Should().ContainSingle().Subject;
        TraceIdOf(logEvent).Should().Be("trace-downstream");
        logEvent.Properties["QuoteId"].ToString().Should().Be("42");
    }

    [Fact]
    public async Task InvokeAsync_EventsAfterAwaitInsideRequest_StillCarryTraceId()
    {
        // The id must survive async hops (thread switches) inside the request.
        var logger = _loggerFactory.CreateLogger("Downstream");
        var middleware = new CorrelationMiddleware(async _ =>
        {
            logger.LogInformation("Before await");
            await Task.Delay(10);
            await Task.Yield();
            logger.LogInformation("After await");
        });

        await middleware.InvokeAsync(ContextWithTraceId("trace-async"));

        _sink.Events.Should().HaveCount(2)
            .And.OnlyContain(e => TraceIdOf(e) == "trace-async");
    }

    [Fact]
    public async Task InvokeAsync_AfterRequestCompletes_LaterEventsHaveNoTraceId()
    {
        var logger = _loggerFactory.CreateLogger("Caller");
        var middleware = new CorrelationMiddleware(_ =>
        {
            logger.LogInformation("Inside request");
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(ContextWithTraceId("trace-complete"));
        logger.LogInformation("Outside request");

        TraceIdOf(Single("Inside request")).Should().Be("trace-complete");
        TraceIdOf(Single("Outside request")).Should().BeNull();
    }

    [Fact]
    public async Task InvokeAsync_WhenDownstreamThrows_PropagatesExceptionAndDoesNotLeakTraceId()
    {
        var logger = _loggerFactory.CreateLogger("Caller");
        var middleware = new CorrelationMiddleware(_ =>
        {
            logger.LogInformation("About to fail");
            throw new InvalidOperationException("boom");
        });

        var act = () => middleware.InvokeAsync(ContextWithTraceId("trace-failed"));

        // CorrelationMiddleware must not swallow or alter the exception.
        await act.Should().ThrowAsync<InvalidOperationException>().WithMessage("boom");
        logger.LogInformation("After failure");

        TraceIdOf(Single("About to fail")).Should().Be("trace-failed");
        TraceIdOf(Single("After failure")).Should().BeNull();
    }

    [Fact]
    public async Task InvokeAsync_RequestAfterFailedRequest_UsesOnlyItsOwnTraceId()
    {
        var logger = _loggerFactory.CreateLogger("Downstream");
        var shouldThrow = true;
        var middleware = new CorrelationMiddleware(_ =>
        {
            logger.LogInformation("Handling request");
            if (shouldThrow)
                throw new InvalidOperationException("first request fails");
            return Task.CompletedTask;
        });

        await FluentActions.Awaiting(() => middleware.InvokeAsync(ContextWithTraceId("trace-1")))
            .Should().ThrowAsync<InvalidOperationException>();
        shouldThrow = false;
        await middleware.InvokeAsync(ContextWithTraceId("trace-2"));

        _sink.Events.Select(TraceIdOf).Should().Equal("trace-1", "trace-2");
    }

    [Fact]
    public async Task InvokeAsync_SequentialRequests_EachGetTheirOwnTraceId()
    {
        var logger = _loggerFactory.CreateLogger("Downstream");
        var middleware = new CorrelationMiddleware(context =>
        {
            logger.LogInformation("Handling {Path}", context.Request.Path.Value);
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(ContextWithTraceId("trace-a", "/a"));
        await middleware.InvokeAsync(ContextWithTraceId("trace-b", "/b"));

        _sink.Events.Should().HaveCount(2);
        TraceIdOf(_sink.Events.Single(e => PropertyOf(e, "Path") == "/a")).Should().Be("trace-a");
        TraceIdOf(_sink.Events.Single(e => PropertyOf(e, "Path") == "/b")).Should().Be("trace-b");
    }

    [Fact]
    public async Task InvokeAsync_ConcurrentRequests_DoNotSeeEachOthersTraceId()
    {
        const int requestCount = 25;
        var logger = _loggerFactory.CreateLogger("Downstream");
        var started = 0;
        var allStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var middleware = new CorrelationMiddleware(async context =>
        {
            var requestNumber = (int)context.Items["RequestNumber"]!;
            logger.LogInformation("Start {RequestNumber}", requestNumber);

            // Hold every request open until all have started, so all 25 LogContext
            // scopes are alive at the same time and the requests truly overlap.
            if (Interlocked.Increment(ref started) == requestCount)
                allStarted.SetResult();
            await allStarted.Task;

            logger.LogInformation("End {RequestNumber}", requestNumber);
        });

        var requests = Enumerable.Range(1, requestCount).Select(number => Task.Run(() =>
        {
            var context = ContextWithTraceId($"trace-{number}");
            context.Items["RequestNumber"] = number;
            return middleware.InvokeAsync(context);
        }));
        await Task.WhenAll(requests);

        _sink.Events.Should().HaveCount(requestCount * 2);
        foreach (var logEvent in _sink.Events)
        {
            var number = PropertyOf(logEvent, "RequestNumber");
            TraceIdOf(logEvent).Should().Be($"trace-{number}");
        }
        _sink.Events.Select(TraceIdOf).Distinct().Should().HaveCount(requestCount);
    }

    [Fact]
    public async Task ExceptionMiddleware_InsideCorrelationMiddleware_LogsErrorWithTraceId()
    {
        // Mirrors the production order: CorrelationMiddleware -> ExceptionMiddleware -> endpoint.
        var exceptionMiddleware = new ExceptionMiddleware(
            _ => throw new InvalidOperationException("endpoint failed"),
            _loggerFactory.CreateLogger<ExceptionMiddleware>());
        var pipeline = new CorrelationMiddleware(exceptionMiddleware.InvokeAsync);
        var context = ContextWithTraceId("trace-error", "/api/quotes/1");
        context.Response.Body = new MemoryStream();

        await pipeline.InvokeAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);
        var errorEvent = _sink.Events.Should().ContainSingle().Subject;
        errorEvent.Level.Should().Be(LogEventLevel.Error);
        errorEvent.Exception.Should().BeOfType<InvalidOperationException>();
        TraceIdOf(errorEvent).Should().Be("trace-error");
        PropertyOf(errorEvent, "Path").Should().Be("/api/quotes/1");
    }

    [Fact]
    public async Task InvokeAsync_PreservesOuterLogContextProperties()
    {
        var logger = _loggerFactory.CreateLogger("Downstream");
        var middleware = new CorrelationMiddleware(_ =>
        {
            logger.LogInformation("Inside");
            return Task.CompletedTask;
        });

        using (Serilog.Context.LogContext.PushProperty("Outer", "kept"))
        {
            await middleware.InvokeAsync(ContextWithTraceId("trace-nested"));
            logger.LogInformation("Outer only");
        }

        var inside = Single("Inside");
        TraceIdOf(inside).Should().Be("trace-nested");
        PropertyOf(inside, "Outer").Should().Be("kept");

        var outer = Single("Outer only");
        TraceIdOf(outer).Should().BeNull();
        PropertyOf(outer, "Outer").Should().Be("kept");
    }

    [Fact]
    public async Task InvokeAsync_WithActivity_UsesW3CTraceId_MatchingSerilogBuiltInTraceId()
    {
        // With OpenTelemetry the request runs inside an Activity (the server span).
        var logger = _loggerFactory.CreateLogger("Downstream");
        var middleware = new CorrelationMiddleware(_ =>
        {
            logger.LogInformation("Inside traced request");
            return Task.CompletedTask;
        });

        using var requestSpan = new System.Diagnostics.Activity("request")
            .SetIdFormat(System.Diagnostics.ActivityIdFormat.W3C)
            .Start();
        await middleware.InvokeAsync(ContextWithTraceId("connection:00000001"));
        requestSpan.Stop();

        var logEvent = Single("Inside traced request");
        var expected = requestSpan.TraceId.ToHexString();
        TraceIdOf(logEvent).Should().Be(expected).And.NotBe("connection:00000001");
        // Serilog's built-in LogEvent.TraceId (captured from Activity.Current) agrees,
        // so each event carries one trace id, not two conflicting ones.
        logEvent.TraceId.Should().NotBeNull();
        logEvent.TraceId!.Value.ToHexString().Should().Be(expected);
        logEvent.SpanId!.Value.ToHexString().Should().Be(requestSpan.SpanId.ToHexString());
    }

    [Fact]
    public async Task InvokeAsync_ConcurrentTracedRequests_EachLogsItsOwnW3CTraceId()
    {
        const int requestCount = 20;
        var logger = _loggerFactory.CreateLogger("Downstream");
        var started = 0;
        var allStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var expectedByRequest = new ConcurrentDictionary<int, string>();

        var middleware = new CorrelationMiddleware(async context =>
        {
            var number = (int)context.Items["RequestNumber"]!;
            logger.LogInformation("Start {RequestNumber}", number);
            if (Interlocked.Increment(ref started) == requestCount)
                allStarted.SetResult();
            await allStarted.Task;
            logger.LogInformation("End {RequestNumber}", number);
        });

        var requests = Enumerable.Range(1, requestCount).Select(number => Task.Run(async () =>
        {
            System.Diagnostics.Activity.Current = null; // each request is its own trace
            using var span = new System.Diagnostics.Activity("request")
                .SetIdFormat(System.Diagnostics.ActivityIdFormat.W3C)
                .Start();
            expectedByRequest[number] = span.TraceId.ToHexString();
            var context = ContextWithTraceId($"connection:{number}");
            context.Items["RequestNumber"] = number;
            await middleware.InvokeAsync(context);
        }));
        await Task.WhenAll(requests);

        _sink.Events.Should().HaveCount(requestCount * 2);
        foreach (var logEvent in _sink.Events)
        {
            var number = int.Parse(PropertyOf(logEvent, "RequestNumber")!);
            TraceIdOf(logEvent).Should().Be(expectedByRequest[number]);
        }
        expectedByRequest.Values.Distinct().Should().HaveCount(requestCount);
    }

    private LogEvent Single(string messageTemplate) =>
        _sink.Events.Single(e => e.MessageTemplate.Text == messageTemplate);

    private static DefaultHttpContext ContextWithTraceId(string traceId, string path = "/")
    {
        var context = new DefaultHttpContext { TraceIdentifier = traceId };
        context.Request.Path = path;
        return context;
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
    }
}
