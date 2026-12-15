
using Microsoft.AspNetCore.Mvc;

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

        var problem = new ProblemDetails
        {
            Status = statusCode,
            Title = title,
            Detail = detail,
            Instance = context.Request.Path
        };

        problem.Extensions["traceId"] =
            context.TraceIdentifier;

        // Pass the content type explicitly: WriteAsJsonAsync would
        // otherwise overwrite it with "application/json".
        await context.Response.WriteAsJsonAsync(
            problem,
            options: null,
            contentType: "application/problem+json",
            cancellationToken: context.RequestAborted);
    }
}
