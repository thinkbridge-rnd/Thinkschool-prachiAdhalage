
using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json;

namespace QuotesApi;

public class ExceptionMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionMiddleware> _logger;

    public ExceptionMiddleware(
        RequestDelegate next,
        ILogger<ExceptionMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (OperationCanceledException)
            when (context.RequestAborted.IsCancellationRequested)
        {
            _logger.LogInformation(
                "Request was cancelled: {Path}",
                context.Request.Path);
        }
        catch (BadHttpRequestException ex)
        {
            // Client sent a bad request (e.g. malformed JSON body).
            // This is the client's fault, so return 400, not 500.
            _logger.LogWarning(
                ex,
                "Bad request for {Path}",
                context.Request.Path);

            if (context.Response.HasStarted)
                throw;

            await WriteProblemAsync(
                context,
                ex.StatusCode,
                "Invalid request.",
                ex.Message);
        }
        catch (Exception ex)
        {
            // ExceptionMiddleware handles the exception, so ASP.NET Core
            // instrumentation never sees it: record it on the request span.
            Activity.Current?.AddException(ex);

            _logger.LogError(
                ex,
                "An unexpected error occurred for {Path}",
                context.Request.Path);

            if (context.Response.HasStarted)
                throw;

            await WriteProblemAsync(
                context,
                StatusCodes.Status500InternalServerError,
                "An unexpected error occurred.",
                "Please try again later.");
        }
    }

    private static async Task WriteProblemAsync(
        HttpContext context,
        int statusCode,
        string title,
        string detail)
    {
        context.Response.Clear();
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/problem+json";

        var problem = new ProblemDetails
        {
            Status = statusCode,
            Title = title,
            Detail = detail,
            Instance = context.Request.Path
        };

        // Same W3C trace id as the logs and the OpenTelemetry trace.
        problem.Extensions["traceId"] =
            CorrelationMiddleware.GetTraceId(context);

        var json = JsonSerializer.Serialize(problem);
        await context.Response.WriteAsync(
            json,
            context.RequestAborted);
    }
}
