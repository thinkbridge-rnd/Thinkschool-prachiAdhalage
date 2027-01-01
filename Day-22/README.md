# Day 22: Resilience with Polly

The outbound dependency is the external quote service behind `GET /api/quotes/{id}/recommendations`. It is now wrapped in a Polly v8 pipeline (via `Microsoft.Extensions.Http.Resilience`) with:

- **retry with exponential backoff + jitter**, only for idempotent requests
- a **circuit breaker**
- **timeouts**: one per attempt, plus one for the whole call
- a **bulkhead** that limits concurrent calls

The proof below shows the breaker **opening under sustained failure, half-opening after the break, and closing again once the dependency recovers**. When Polly rejects a call (circuit open, bulkhead full or timeout), the endpoint still returns **200** with `external: null` instead of failing.

---

## The resilience pipeline

`QuotesApi/Resilience/ExternalServiceResilience.cs`

```csharp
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
            .AddRateLimiter(CreateBulkheadOptions(settings, logger, clientName))           // bulkhead
            .AddTimeout(settings.TotalTimeout)                                             // whole call
            .AddRetry(CreateRetryOptions(settings, logger, clientName))                    // backoff, idempotent only
            .AddCircuitBreaker(CreateCircuitBreakerOptions(settings, logger, clientName))  // breaker
            .AddTimeout(settings.AttemptTimeout);                                          // each attempt
    });

    return builder;
}
```

### Bulkhead

```csharp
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
```

### Retry (idempotent only)

```csharp
var options = new HttpRetryStrategyOptions
{
    MaxRetryAttempts = settings.MaxRetryAttempts,
    BackoffType = DelayBackoffType.Exponential,
    UseJitter = true,
    Delay = settings.RetryBaseDelay,
    MaxDelay = settings.RetryMaxDelay,
    // Default ShouldHandle: only transient failures
    // (HttpRequestException, TimeoutRejectedException, 5xx, 408, 429).
    OnRetry = args => { /* logs retry number, delay and reason */ return default; }
};

// Never auto-retry POST, PUT, PATCH, DELETE or CONNECT: a request that timed out
// may already have been applied server-side, so a retry could duplicate it.
options.DisableForUnsafeHttpMethods();
```

### Circuit breaker

```csharp
public static HttpCircuitBreakerStrategyOptions CreateCircuitBreakerOptions(
    HttpResilienceSettings settings, ILogger logger, string clientName = ClientName) => new()
{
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
```

### Wiring it to the dependency

`QuotesApi/Recommendations/RecommendationExtensions.cs`

```csharp
services.AddHttpResilienceSettings(configuration);
services.AddHttpClient<QuoteRecommendationClient>(client =>
        client.BaseAddress = new Uri(baseUrl))
    .AddQuotesResilienceHandler("quote-service");
```

The pipeline owns the timeouts, so the old 5 s `HttpClient.Timeout` was removed. It would have cancelled the call in the middle of the retries.

`QuotesApi/Recommendations/QuoteRecommendationClient.cs` has the fallback:

```csharp
catch (Exception ex) when (
    ex is HttpRequestException or JsonException or Polly.ExecutionRejectedException ||
    (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
{
    logger.LogWarning("External quote service call failed: {ErrorType}", ex.GetType().Name);
    return null;   // recommendations still return 200, with external = null
}
```

`ExecutionRejectedException` is the base class of `BrokenCircuitException`, `TimeoutRejectedException` and `RateLimiterRejectedException`.

### Settings (`appsettings.json`, section `HttpResilience`)

```json
"HttpResilience": {
  "MaxRetryAttempts": 3,
  "RetryBaseDelay": "00:00:01",
  "RetryMaxDelay": "00:00:30",
  "CircuitBreakerFailureRatio": 0.5,
  "CircuitBreakerSamplingDuration": "00:00:30",
  "CircuitBreakerMinimumThroughput": 10,
  "CircuitBreakerBreakDuration": "00:00:30",
  "AttemptTimeout": "00:00:10",
  "TotalTimeout": "00:00:30",
  "BulkheadMaxConcurrency": 10,
  "BulkheadQueueLimit": 5
}
```

| Layer (outermost first) | Behaviour |
|---|---|
| Bulkhead | At most 10 calls in flight and 5 waiting. Any further call is rejected at once with `RateLimiterRejectedException`. |
| Total timeout (30 s) | Caps the whole call, including all attempts and backoff delays. |
| Retry (3, exponential + jitter) | Retries only transient failures (5xx, 408, 429, network errors, timeouts). **Never retries POST, PUT, PATCH or DELETE.** |
| Circuit breaker | Opens when at least 50% of calls fail within 30 s, once at least 10 calls have been seen. Fails fast for 30 s, then lets one trial call through. |
| Attempt timeout (10 s) | Cancels each attempt after 10 s. A timeout counts as a transient failure. |

**Why the breaker sits inside retry:** every attempt counts toward the failure ratio. Once the breaker opens, the remaining retries are rejected immediately instead of calling a dependency that is down.

---

## Proof: breaker opens, half-opens, recovers

### Setup

The API ran in Development. `Recommendations:BaseUrl` pointed at a Development-only fake quote service (`Resilience/FakeQuoteServiceEndpoints.cs`) that can be switched between `healthy` (200), `failing` (500) and `slow` (15 s). Its `/status` endpoint reports `calls`, the number of requests that actually reached it.

The demo shortened the breaker settings on the command line so it opens faster. `appsettings.json` was not changed.

```powershell
dotnet run --launch-profile http -- `
  --Recommendations:BaseUrl=http://localhost:5130/api/dev/fake-quote-service/ `
  --HttpResilience:CircuitBreakerMinimumThroughput=5 `
  --HttpResilience:CircuitBreakerBreakDuration=00:00:10 `
  --HttpResilience:RetryBaseDelay=00:00:00.200
```

Each line below is one `GET /api/quotes/1/recommendations` request:

```
== 1. healthy
17:13:44 healthy       -> HTTP 200 0.402s external=OK   | fake service: {"mode":"healthy","calls":1}
== 2. dependency starts failing (sustained 500s)
17:13:45 req 1         -> HTTP 200 0.718s external=null | fake service: {"mode":"failing","calls":5}
17:13:45 req 2         -> HTTP 200 0.019s external=null | fake service: {"mode":"failing","calls":5}
17:13:46 req 3         -> HTTP 200 0.019s external=null | fake service: {"mode":"failing","calls":5}
17:13:46 req 4         -> HTTP 200 0.008s external=null | fake service: {"mode":"failing","calls":5}
== 3. circuit open: fail fast, dependency not called
17:13:47 req 5         -> HTTP 200 0.008s external=null | fake service: {"mode":"failing","calls":5}
17:13:47 req 6         -> HTTP 200 0.009s external=null | fake service: {"mode":"failing","calls":5}
17:13:48 req 7         -> HTTP 200 0.012s external=null | fake service: {"mode":"failing","calls":5}
== 4. dependency recovers; wait past the 10 s break
17:14:00 req 8 (trial) -> HTTP 200 0.027s external=OK   | fake service: {"mode":"healthy","calls":6}
17:14:00 req 9         -> HTTP 200 0.009s external=OK   | fake service: {"mode":"healthy","calls":7}
```

- **req 1:** made 4 attempts (1 call plus 3 backed-off retries), so `calls` went from 1 to 5. The 4th failure tripped the breaker: 4 of 5 calls failed (80%, above the 50% threshold).
- **req 2 to 7:** the circuit is **open**. Each answers in about 10 ms and `calls` **stays at 5**, so the dependency is not called at all. Users still get 200 with the fallback.
- **req 8:** after the 10 s break the circuit is **half-open**. One trial call reached the service (`calls` went to 6) and succeeded, so the circuit **closed**. **req 9** is back to normal.

### Logs: opening, then half-open, then recovery

```
[17:13:44 WRN] Retrying quote-service request: retry 1 of 3 in 110 ms. Reason: HTTP 500
[17:13:44 WRN] Retrying quote-service request: retry 2 of 3 in 185 ms. Reason: HTTP 500
[17:13:44 WRN] Retrying quote-service request: retry 3 of 3 in 294 ms. Reason: HTTP 500
[17:13:45 ERR] Circuit breaker for quote-service OPENED for 10000 ms
[17:13:45 WRN] External quote service call failed: HttpRequestException
[17:13:45 WRN] External quote service call failed: BrokenCircuitException      (x6, req 2-7)
[17:13:59 INF] Circuit breaker for quote-service half-open: sending trial request
[17:13:59 INF] Circuit breaker for quote-service closed
```

### Metrics: Polly telemetry events

Polly emits these events on its `Polly` meter as the `resilience.polly.strategy.events` metric, and also logs them:

```
[17:13:44 WRN] Polly: Resilience event occurred. EventName: 'OnRetry', Source: 'QuoteRecommendationClient-default//Retry', Result: '500'      (x3)
[17:13:45 ERR] Polly: Resilience event occurred. EventName: 'OnCircuitOpened', Source: 'QuoteRecommendationClient-default//CircuitBreaker', Result: '500'
[17:13:45 INF] Polly: Resilience pipeline executed. Result: 'The circuit is now open and is not allowing calls.', Execution Time: 2.9524ms
[17:13:46 INF] Polly: Resilience pipeline executed. Result: 'The circuit is now open and is not allowing calls.', Execution Time: 0.2079ms
[17:13:59 WRN] Polly: Resilience event occurred. EventName: 'OnCircuitHalfOpened', Source: 'QuoteRecommendationClient-default//CircuitBreaker'
[17:13:59 INF] Polly: Resilience event occurred. EventName: 'OnCircuitClosed', Source: 'QuoteRecommendationClient-default//CircuitBreaker', Result: '200'
```

Event counts for the whole live session (the breaker demo plus the bulkhead check below):

| Polly event | Count |
|---|---|
| OnRetry | 15 |
| OnTimeout | 13 |
| OnCircuitOpened | 2 |
| OnCircuitHalfOpened | 2 |
| OnCircuitClosed | 2 |
| OnRateLimiterRejected (bulkhead) | 10 |

The second open, half-open and closed cycle came from the slow-mode bulkhead check: attempt timeouts tripped the breaker, and it recovered.

The `Polly` meter is registered with OpenTelemetry (`AddMeter("Polly")`). To watch these counters live:

```powershell
dotnet tool install -g dotnet-counters
dotnet-counters monitor -n QuotesApi --counters Polly
```

### Bulkhead

With the fake service in `slow` mode, 25 requests were sent at the same time:

```
     10 200 <1s (fast)       <- rejected by the bulkhead at once, fallback external=null
     15 200 >=1s (waited)    <- 10 in flight + 5 queued
[17:14:22 WRN] Bulkhead for quote-service rejected a call: 10 in flight and 5 queued
[17:14:22 ERR] Polly: Resilience event occurred. EventName: 'OnRateLimiterRejected', Source: 'QuoteRecommendationClient-default//RateLimiter'
```

### Unit test (repeatable)

`Quotes.Tests.Unit/Resilience/ExternalServiceResilienceTests.cs`, test `CircuitBreaker_OpensUnderSustainedFailure_ThenHalfOpens_AndRecovers`, runs with minimum throughput 2 and a 500 ms break. It checks that:

- the dependency is not called while the circuit is open
- exactly one trial call is made after the break
- the breaker logs appear in this order:

```
Circuit breaker for my-service OPENED for 500 ms
Circuit breaker for my-service half-open: sending trial request
Circuit breaker for my-service closed
```

Other resilience tests cover these cases:

- retry with backoff
- 4xx responses are not retried
- **POST is not retried**
- a slow response times out each attempt
- the bulkhead rejects calls beyond its concurrency and queue limits without calling the dependency

```powershell
cd Day-22\QuotesApi
dotnet test Quotes.Tests.Unit --filter "FullyQualifiedName~ExternalServiceResilienceTests"
```

| Suite | Result |
|---|---|
| Resilience tests | 11 / 11 passed |
| Unit (`Quotes.Tests.Unit`) | 224 / 224 passed |
