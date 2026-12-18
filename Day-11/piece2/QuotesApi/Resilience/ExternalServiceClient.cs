using System.Net.Http.Json;

namespace QuotesApi.Resilience;

/// <summary>
/// Thin wrapper over the resilient "my-service" named HttpClient.
///
/// Why this exists: the Quotes API currently makes no outbound HTTP calls of
/// its own (Entra ID token validation uses the JwtBearer handler's internal
/// metadata backchannel, which we intentionally leave untouched). This client
/// is the single, clearly separated place where future downstream calls go,
/// so they automatically get retry + circuit breaker + timeout.
///
/// Failures are never swallowed: non-success status codes become
/// <see cref="HttpRequestException"/>, and Polly's BrokenCircuitException /
/// TimeoutRejectedException propagate to the caller unchanged.
/// </summary>
public sealed class ExternalServiceClient(
    IHttpClientFactory httpClientFactory,
    ILogger<ExternalServiceClient> logger)
{
    public async Task<T?> GetJsonAsync<T>(string requestUri, CancellationToken cancellationToken = default)
    {
        var client = httpClientFactory.CreateClient(ExternalServiceResilience.ClientName);

        try
        {
            using var response = await client.GetAsync(requestUri, cancellationToken);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<T>(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Log with context, then rethrow: the caller decides how to respond.
            logger.LogError(ex,
                "Outbound call to {ClientName} {RequestUri} failed after resilience handling",
                ExternalServiceResilience.ClientName, requestUri);
            throw;
        }
    }
}
