using System.Diagnostics;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using QuotesApi;

namespace Quotes.Tests.Unit.Tracing;

public class ExceptionMiddlewareTracingTests
{
    [Fact]
    public async Task UnhandledException_WithActivity_ReturnsW3CTraceIdAndRecordsExceptionOnSpan()
    {
        var middleware = new ExceptionMiddleware(
            _ => throw new InvalidOperationException("endpoint failed"),
            NullLogger<ExceptionMiddleware>.Instance);
        var context = new DefaultHttpContext { TraceIdentifier = "connection:00000001" };
        context.Response.Body = new MemoryStream();

        using var requestSpan = SpanCollector.StartRoot();
        await middleware.InvokeAsync(context);
        requestSpan.Stop();

        context.Response.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);
        var traceId = await ReadTraceIdAsync(context);
        traceId.Should().Be(requestSpan.TraceId.ToHexString())
            .And.NotBe("connection:00000001");

        var exceptionEvent = requestSpan.Events.Should().ContainSingle(e => e.Name == "exception").Subject;
        exceptionEvent.Tags.Should().Contain(tag =>
            tag.Key == "exception.type" &&
            (string?)tag.Value == typeof(InvalidOperationException).FullName);
    }

    [Fact]
    public async Task UnhandledException_WithoutActivity_FallsBackToTraceIdentifier()
    {
        var previous = Activity.Current;
        Activity.Current = null;
        try
        {
            var middleware = new ExceptionMiddleware(
                _ => throw new InvalidOperationException("endpoint failed"),
                NullLogger<ExceptionMiddleware>.Instance);
            var context = new DefaultHttpContext { TraceIdentifier = "connection:00000002" };
            context.Response.Body = new MemoryStream();

            await middleware.InvokeAsync(context);

            (await ReadTraceIdAsync(context)).Should().Be("connection:00000002");
        }
        finally
        {
            Activity.Current = previous;
        }
    }

    private static async Task<string?> ReadTraceIdAsync(HttpContext context)
    {
        context.Response.Body.Position = 0;
        using var document = await JsonDocument.ParseAsync(context.Response.Body);
        return document.RootElement.GetProperty("traceId").GetString();
    }
}
