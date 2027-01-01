using System.Threading.RateLimiting;
using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly;

namespace QuotesApi.Resilience;

/// <summary>
/// Polly v8 resilience pipeline for outbound HTTP calls, registered with
/// Microsoft.Extensions.Http.Resilience (the modern replacement for the
/// obsolete Microsoft.Extensions.Http.Polly package).
///
/// Pipeline order (outermost first):
///   bulkhead -> total timeout -> retry -> circuit breaker -> attempt timeout -> HTTP call
///
/// - bulkhead: at most N calls in flight (plus a small queue); the rest are
///   rejected at once instead of piling up threads and sockets.
/// - total timeout: caps the whole call, retries and backoff included.
/// - retry: exponential backoff + jitter, idempotent methods only.
/// - circuit breaker: inside retry, so every attempt counts, and once it is
///   open the remaining retries fail fast without calling the dependency.
/// - attempt timeout: each single attempt gets its own limit.
///
/// Used by the "my-service" client and (Day 22) by the external quote service
/// behind GET /api/quotes/{id}/recommendations.
/// </summary>
public static class ExternalServiceResilience
{
    public const string ClientName = "my-service";
    public const string PipelineName = "default";
    public const string LoggerCategory = "QuotesApi.Resilience.ExternalService";

    public static IHttpClientBuilder AddExternalServiceClient(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddHttpResilienceSettings(configuration);
        services.AddTransient<ExternalServiceClient>();

        return services.AddHttpClient(ClientName, client =>
        {
            // Base address is optional configuration; no URL or secret is hardcoded.
            var baseAddress = configuration["ExternalService:BaseAddress"];
            if (!string.IsNullOrWhiteSpace(baseAddress))
                client.BaseAddress = new Uri(baseAddress);
        })
        .AddQuotesResilienceHandler(ClientName);
    }

    /// <summary>Binds and validates the "HttpResilience" section (safe to call more than once).</summary>
    public static IServiceCollection AddHttpResilienceSettings(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddOptions<HttpResilienceSettings>()
            .Bind(configuration.GetSection(HttpResilienceSettings.SectionName))
            .Validate(s => s.MaxRetryAttempts >= 1, "HttpResilience:MaxRetryAttempts must be >= 1")
            .Validate(s => s.CircuitBreakerFailureRatio is > 0 and <= 1,
                "HttpResilience:CircuitBreakerFailureRatio must be in (0, 1]")
            .Validate(s => s.BulkheadMaxConcurrency >= 1 && s.BulkheadQueueLimit >= 0,
                "HttpResilience:BulkheadMaxConcurrency must be >= 1 and BulkheadQueueLimit >= 0")
            .Validate(s => s.TotalTimeout >= s.AttemptTimeout,
                "HttpResilience:TotalTimeout must be >= AttemptTimeout")
            .ValidateOnStart();

        return services;
    }

    /// <summary>Adds the full pipeline to an HttpClient. clientName is used in the logs.</summary>
    public static IHttpClientBuilder AddQuotesResilienceHandler(
        this IHttpClientBuilder builder,
        string clientName)
    {
        builder.AddResilienceHandler(PipelineName, (pipeline, context) =>
        {
            var settings = context.ServiceProvider
                .GetRequiredService<IOptions<HttpResilienceSettings>>().Value;
            var logger = context.ServiceProvider
                .GetRequiredService<ILoggerFactory>().CreateLogger(LoggerCategory);

            pipeline
                .AddRateLimiter(CreateBulkheadOptions(settings, logger, clientName))
                .AddTimeout(settings.TotalTimeout)
                .AddRetry(CreateRetryOptions(settings, logger, clientName))
                .AddCircuitBreaker(CreateCircuitBreakerOptions(settings, logger, clientName))
                .AddTimeout(settings.AttemptTimeout);
        });

        return builder;
    }

    /// <summary>Bulkhead = concurrency limiter: N calls in flight, a small queue, the rest rejected.</summary>
    public static HttpRateLimiterStrategyOptions CreateBulkheadOptions(
        HttpResilienceSettings settings, ILogger logger, string clientName = ClientName) => new()
    {
        DefaultRateLimiterOptions = new ConcurrencyLimiterOptions
        {
            PermitLimit = settings.BulkheadMaxConcurrency,
            QueueLimit = settings.BulkheadQueueLimit,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst
        },
        OnRejected = _ =>
        {
            logger.LogWarning(
                "Bulkhead for {ClientName} rejected a call: {MaxConcurrency} in flight and {QueueLimit} queued",
                clientName, settings.BulkheadMaxConcurrency, settings.BulkheadQueueLimit);
            return default;
        }
    };

    public static HttpRetryStrategyOptions CreateRetryOptions(
        HttpResilienceSettings settings, ILogger logger, string clientName = ClientName)
    {
        var options = new HttpRetryStrategyOptions
        {
            MaxRetryAttempts = settings.MaxRetryAttempts,
            // Exponential backoff + jitter: waits grow (~1s, 2s, 4s) and are
            // randomised to avoid a thundering herd against a recovering service.
            BackoffType = DelayBackoffType.Exponential,
            UseJitter = true,
            Delay = settings.RetryBaseDelay,
            MaxDelay = settings.RetryMaxDelay,
            // ShouldHandle keeps the library default: only transient failures
            // (HttpRequestException, TimeoutRejectedException, 5xx, 408, 429).
            // Non-transient responses such as 400/401/404 are NOT retried, and
            // neither is an open circuit (BrokenCircuitException).
            OnRetry = args =>
            {
                // Log every retry with the reason and the backoff chosen.
                logger.LogWarning(args.Outcome.Exception,
                    "Retrying {ClientName} request: retry {RetryNumber} of {MaxRetries} in {RetryDelayMs} ms. Reason: {Reason}",
                    clientName,
                    args.AttemptNumber + 1,
                    settings.MaxRetryAttempts,
                    // RetryDelay is a TimeSpan; log whole milliseconds (1000 ms = 1 s).
                    Math.Round(args.RetryDelay.TotalMilliseconds),
                    args.Outcome.Exception?.GetType().Name
                        ?? $"HTTP {(int?)args.Outcome.Result?.StatusCode}");
                return default;
            }
        };

        // Never auto-retry non-idempotent / unsafe methods (POST, PUT, PATCH,
        // DELETE, CONNECT): a request that timed out may already have been
        // applied server-side, and a retry could create a duplicate.
        options.DisableForUnsafeHttpMethods();
        return options;
    }

    public static HttpCircuitBreakerStrategyOptions CreateCircuitBreakerOptions(
        HttpResilienceSettings settings, ILogger logger, string clientName = ClientName) => new()
    {
        // Open when >= 50% of calls fail within a 30s window (once at least
        // MinimumThroughput calls have been seen), then fail fast with
        // BrokenCircuitException for BreakDuration before probing again.
        FailureRatio = settings.CircuitBreakerFailureRatio,
        SamplingDuration = settings.CircuitBreakerSamplingDuration,
        MinimumThroughput = settings.CircuitBreakerMinimumThroughput,
        BreakDuration = settings.CircuitBreakerBreakDuration,
        OnOpened = args =>
        {
            logger.LogError(args.Outcome.Exception,
                "Circuit breaker for {ClientName} OPENED for {BreakDurationMs} ms",
                clientName, args.BreakDuration.TotalMilliseconds);
            return default;
        },
        OnHalfOpened = _ =>
        {
            logger.LogInformation("Circuit breaker for {ClientName} half-open: sending trial request", clientName);
            return default;
        },
        OnClosed = _ =>
        {
            logger.LogInformation("Circuit breaker for {ClientName} closed", clientName);
            return default;
        }
    };
}
