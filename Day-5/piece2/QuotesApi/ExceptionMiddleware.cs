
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

            context.Response.Clear();
            context.Response.StatusCode =
                StatusCodes.Status500InternalServerError;

            context.Response.ContentType =
                "application/problem+json";

            var problem = new ProblemDetails
            {
                Status = 500,
                Title = "An unexpected error occurred.",
                Detail = "Please try again later.",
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
}
