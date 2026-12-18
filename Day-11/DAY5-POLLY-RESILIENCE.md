# Day 5 – Polly resilience for outbound HTTP calls

Copied from `Day-4/piece5`, the latest Day 4 working copy, which already has Serilog, OpenTelemetry and Application Insights. Day 4 itself was not modified.

## What was found during inspection

| Check | Result |
|---|---|
| Outgoing `HttpClient` calls in app code | **None.** The API only talks to SQLite/SQL Server through EF Core. |
| Entra ID token validation | Uses the `JwtBearer` handler's own internal backchannel to download OIDC metadata and signing keys. Its `ConfigurationManager` already handles caching and refresh. **Left untouched** so authentication is not changed. |
| Existing DI | `AddInfrastructure` (EF Core and repositories), auth services and authorization handlers. |
| OpenTelemetry | Traces and metrics already include `AddHttpClientInstrumentation()`. Azure Monitor is added when the connection string is set. |
| Target framework / tests | `net10.0`. xUnit, FluentAssertions and NSubstitute. Unit and integration projects. |

Because no real downstream call exists, a **small, separate named client** `"my-service"` was added, with a thin typed wrapper (`ExternalServiceClient`). Future outbound calls should go through it so they get resilience automatically. No new endpoints were added and existing API behaviour is unchanged.

## Concepts

**Polly** is a .NET resilience library. Polly v8 builds a *pipeline* of strategies (retry, circuit breaker, timeout and others) that wraps a call. `Microsoft.Extensions.Http.Resilience` plugs Polly v8 into `IHttpClientFactory` as a `DelegatingHandler`. It replaces the obsolete `Microsoft.Extensions.Http.Polly`.

**Retry with exponential backoff and jitter.** A transient failure is tried again, and the wait doubles each time (about 1s, 2s, 4s). *Jitter* randomises each wait so that many instances do not retry at the same moment and overload a service that is recovering (the "thundering herd"). Only transient failures are retried: `HttpRequestException`, attempt timeouts, 5xx, 408 and 429. A 400, 401 or 404 is returned immediately.

**Circuit breaker.** It tracks the failure ratio over a sliding window. When ≥ 50% of calls fail within 30s (with at least 10 calls seen), the circuit **opens**. For the break duration every call fails immediately with `BrokenCircuitException` and never reaches the struggling service. After that, one trial call is let through (half-open). If it succeeds the circuit closes, otherwise it opens again.

**Timeout.** Each attempt is cancelled after 10s, raising `TimeoutRejectedException`. This stops a hung downstream service from tying up request threads, sockets and the caller's own SLA. Timeouts count as transient, so they are retried and they count towards the circuit breaker.

**Pipeline order** (outermost first): `retry → circuit breaker → timeout → HTTP`.

**Retry logging.** The `OnRetry` callback logs a `Warning` through `ILogger` for **every** retry. The log includes the retry number, the backoff delay in ms and the reason (HTTP status or exception type):

```
Retrying my-service request: retry 1 of 3 in 1043 ms. Reason: HTTP 503
```

`ILogger` is routed into Serilog, so the entry shows up in the console. When `APPLICATIONINSIGHTS_CONNECTION_STRING` is set it also goes to Application Insights, along with the TraceId/SpanId. Circuit open, half-open and closed transitions are logged too. The resilience library also adds Polly's own telemetry, and the `Polly` meter has been added to the OpenTelemetry metrics.

**Never swallowing failures.** When retries run out, the failure is passed back to the caller:
- A final 5xx becomes `HttpRequestException` (via `EnsureSuccessStatusCode`).
- `BrokenCircuitException` and `TimeoutRejectedException` are passed through unchanged.

`ExternalServiceClient` logs the failure at `Error` and then **rethrows** it.

**Why blindly retrying POST is dangerous.** POST is not idempotent. If a POST times out, the server may already have done the work and only the response was lost. Retrying could then create duplicate orders or payments, or send an email twice. `DisableForUnsafeHttpMethods()` turns retries off for POST, PUT, PATCH, DELETE and CONNECT. Those calls still get the circuit breaker and the timeout. Retry them only when the server supports idempotency keys.

## Settings (`appsettings.json` → `HttpResilience`)

| Key | Default |
|---|---|
| `MaxRetryAttempts` | 3 |
| `RetryBaseDelay` / `RetryMaxDelay` | 1s / 30s (exponential, jitter on) |
| `CircuitBreakerFailureRatio` | 0.5 |
| `CircuitBreakerSamplingDuration` | 30s |
| `CircuitBreakerMinimumThroughput` | 10 |
| `CircuitBreakerBreakDuration` | 30s |
| `AttemptTimeout` | 10s |

`ExternalService:BaseAddress` is optional and empty by default. No URLs or secrets are hardcoded.

## Files changed (relative to the Day 4 copy)

Created:
- `QuotesApi/Resilience/HttpResilienceSettings.cs`: options class with the defaults.
- `QuotesApi/Resilience/ExternalServiceResilience.cs`: `AddHttpClient("my-service").AddResilienceHandler("default", ...)` plus the retry and circuit breaker option builders.
- `QuotesApi/Resilience/ExternalServiceClient.cs`: typed wrapper that logs failures and rethrows them.
- `Quotes.Tests.Unit/Resilience/ExternalServiceResilienceTests.cs`: 9 tests.
- `DAY5-POLLY-RESILIENCE.md`: this file.

Modified:
- `QuotesApi/QuotesApi.csproj`: adds `Microsoft.Extensions.Http.Resilience` 11.1.0.
- `QuotesApi/Program.cs`: `AddExternalServiceClient(...)` and `.AddMeter("Polly")`.
- `QuotesApi/appsettings.json`: `ExternalService` and `HttpResilience` sections.

## Tests (`Quotes.Tests.Unit/Resilience`)

All tests use an in-memory scripted `HttpMessageHandler` and make no real network calls.

1. Transient 503 → 503 → 200 succeeds after 2 logged retries. This test uses the production 1s base delay and checks the logged ms delays against a stopwatch.
2. Defaults: 3 retries, exponential backoff, jitter, 1s base delay, 50% / 30s breaker, 10s timeout. A further test checks that 4 attempts are made with backoff delays under the cap.
3. Circuit breaker opens, logs `OPENED`, and later calls fail fast without reaching the handler.
4. A slow handler hits the attempt timeout, which is retried 3 times and then raises `TimeoutRejectedException`.
5. When retries run out, `HttpRequestException(503)` propagates and an error is logged. A network exception is also retried and then rethrown.
6. 400 responses and POST requests are not retried.

## Commands

```powershell
cd Day-5/piece4
dotnet restore QuotesApi; dotnet restore Quotes.Tests.Unit; dotnet restore QuotesApi.Tests
dotnet build QuotesApi
dotnet test Quotes.Tests.Unit --filter "FullyQualifiedName~Resilience"   # resilience tests only
dotnet test Quotes.Tests.Unit                                            # all unit tests
dotnet test QuotesApi.Tests                                              # integration tests (slow, ~7 min)
dotnet run --project QuotesApi
```
