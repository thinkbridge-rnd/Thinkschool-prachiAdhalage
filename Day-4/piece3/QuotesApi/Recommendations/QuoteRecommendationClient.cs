using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace QuotesApi.Recommendations;

/// <summary>A quote suggested by the external quote service.</summary>
public sealed record ExternalQuote(
    [property: JsonPropertyName("author")] string? Author,
    [property: JsonPropertyName("quote")] string? Text);

/// <summary>
/// Typed HttpClient for the external quote service. Every call is a real
/// outbound HTTP request, so the HttpClient instrumentation records it as a
/// client span nested under the current span.
/// </summary>
public sealed class QuoteRecommendationClient(
    HttpClient httpClient,
    ILogger<QuoteRecommendationClient> logger)
{
    public const string RandomQuotePath = "quotes/random";

    /// <summary>
    /// Returns a random external quote, or null when the service is
    /// unavailable, so recommendations still work without it.
    /// </summary>
    public async Task<ExternalQuote?> GetRandomQuoteAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            return await httpClient.GetFromJsonAsync<ExternalQuote>(
                RandomQuotePath, cancellationToken);
        }
        catch (Exception ex) when (
            ex is HttpRequestException or JsonException ||
            (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            logger.LogWarning(
                "External quote service call failed: {ErrorType}",
                ex.GetType().Name);
            return null;
        }
    }
}
