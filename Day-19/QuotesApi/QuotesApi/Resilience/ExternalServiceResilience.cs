using Microsoft.Extensions.Http.Resilience;
using Microsoft.Extensions.Options;
using Polly;

namespace QuotesApi.Resilience;

/// <summary>
/// Registers the "my-service" named HttpClient with a Polly v8 resilience
/// pipeline via Microsoft.Extensions.Http.Resilience (the modern replacement
/// for the obsolete Microsoft.Extensions.Http.Polly package).
///
/// Pipeline order (outermost first):
///   retry  ->  circuit breaker  ->  per-attempt timeout  ->  HTTP call
/// so every attempt gets its own 10s timeout, timeouts/5xx count as breaker
/// failures, and once the circuit is open retries stop immediately.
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
        services.AddOptions<HttpResilienceSettings>()
            .Bind(configuration.GetSection(HttpResilienceSettings.SectionName))
            .Validate(s => s.MaxRetryAttempts >= 1, "HttpResilience:MaxRetryAttempts must be >= 1")
            .Validate(s => s.CircuitBreakerFailureRatio is > 0 and <= 1,
                "HttpResilience:CircuitBreakerFailureRatio must be in (0, 1]")
            .ValidateOnStart();

        services.AddTransient<ExternalServiceClient>();

        var builder = services.AddHttpClient(ClientName, client =>
        {
            // Base address is optional configuration; no URL or secret is hardcoded.
            var baseAddress = configuration["ExternalService:BaseAddress"];
            if (!string.IsNullOrWhiteSpace(baseAddress))
                client.BaseAddress = new Uri(baseAddress);
        });

        builder.AddResilienceHandler(PipelineName, (pipeline, context) =>
        {
            var settings = context.ServiceProvider
                .GetRequiredService<IOptions<HttpResilienceSettings>>().Value;
            var logger = context.ServiceProvider
                .GetRequiredService<ILoggerFactory>().CreateLogger(LoggerCategory);

            pipeline
                .AddRetry(CreateRetryOptions(settings, logger))
                .AddCircuitBreaker(CreateCircuitBreakerOptions(settings, logger))
                .AddTimeout(settings.AttemptTimeout);
        });

        return builder;
    }

    public static HttpRetryStrategyOptions CreateRetryOptions(
        HttpResilienceSettings settings, ILogger logger)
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
            // Non-transient responses such as 400/401/404 are NOT retried.
            OnRetry = args =>
            {
                // Log every retry with the reason and the backoff chosen.
                logger.LogWarning(args.Outcome.Exception,
                    "Retrying {ClientName} request: retry {RetryNumber} of {MaxRetries} in {RetryDelayMs} ms. Reason: {Reason}",
                    ClientName,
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
        HttpResilienceSettings settings, ILogger logger) => new()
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
                ClientName, args.BreakDuration.TotalMilliseconds);
            return default;
        },
        OnHalfOpened = _ =>
        {
            logger.LogInformation("Circuit breaker for {ClientName} half-open: sending trial request", ClientName);
            return default;
        },
        OnClosed = _ =>
        {
            logger.LogInformation("Circuit breaker for {ClientName} closed", ClientName);
            return default;
        }
    };
}
