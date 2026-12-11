using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using NSubstitute;
using QuotesApi;
using QuotesApi.Common;

namespace Quotes.Tests.Unit;

public class CommonCoverageTests
{
    [Fact]
    public void SystemClock_ReturnsCurrentUtcTime()
    {
        var before = DateTimeOffset.UtcNow;
        var clock = new SystemClock();

        clock.UtcNow.Should().BeOnOrAfter(before);
        clock.UtcNow.Offset.Should().Be(TimeSpan.Zero);
    }

    [Fact]
    public async Task ExceptionMiddleware_WithUnhandledException_ReturnsProblemDetails()
    {
        var logger = Substitute.For<ILogger<ExceptionMiddleware>>();
        var middleware = new ExceptionMiddleware(
            _ => throw new InvalidOperationException("boom"),
            logger);
        var context = new DefaultHttpContext();
        context.Request.Path = "/api/test";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status500InternalServerError);
        context.Response.ContentType.Should().StartWith("application/problem+json");

        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync();
        body.Should().Contain("\"status\":500");
        body.Should().Contain("An unexpected error occurred.");
    }

    [Fact]
    public async Task ExceptionMiddleware_WithRequestCancellation_DoesNotWrite500()
    {
        var logger = Substitute.For<ILogger<ExceptionMiddleware>>();
        var middleware = new ExceptionMiddleware(
            context => throw new OperationCanceledException(),
            logger);
        var context = new DefaultHttpContext();
        context.RequestAborted = new CancellationToken(canceled: true);

        await middleware.InvokeAsync(context);

        context.Response.StatusCode.Should().Be(StatusCodes.Status200OK);
    }

    [Fact]
    public async Task ExceptionMiddleware_WithExceptionAfterResponseStarted_RethrowsWithoutReplacingResponse()
    {
        var logger = Substitute.For<ILogger<ExceptionMiddleware>>();
        var middleware = new ExceptionMiddleware(
            context =>
            {
                context.Response.StatusCode = StatusCodes.Status418ImATeapot;
                throw new InvalidOperationException("response already started");
            },
            logger);
        var context = new DefaultHttpContext();
        context.Response.Body = new MemoryStream();
        var responseFeature = Substitute.For<IHttpResponseFeature>();
        responseFeature.HasStarted.Returns(true);
        context.Features.Set(responseFeature);

        var act = () => middleware.InvokeAsync(context);

        await act.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("response already started");
        context.Response.StatusCode.Should().Be(StatusCodes.Status418ImATeapot);
        context.Response.Body.Length.Should().Be(0);
    }

}
