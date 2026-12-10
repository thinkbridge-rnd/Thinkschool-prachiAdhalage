using Serilog.Context;

namespace QuotesApi;

/// <summary>
/// Pushes the request's TraceId into Serilog's LogContext so that every log
/// event written while this request is processed (endpoints, services,
/// repositories, ExceptionMiddleware, request summary) carries the same id.
/// Must be registered before every middleware whose logs should be correlated.
/// </summary>
public class CorrelationMiddleware
{
    public const string TraceIdPropertyName = "TraceId";

    private readonly RequestDelegate _next;

    public CorrelationMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        // Disposing the returned handle removes the property again, even when
        // the downstream pipeline throws, so nothing leaks into later work.
        using (LogContext.PushProperty(TraceIdPropertyName, context.TraceIdentifier))
        {
            await _next(context);
        }
    }
}
