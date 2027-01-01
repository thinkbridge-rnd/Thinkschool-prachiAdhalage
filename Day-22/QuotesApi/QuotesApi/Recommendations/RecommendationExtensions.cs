using System.Security.Claims;
using QuotesApi.Diagnostics;
using QuotesApi.Resilience;

namespace QuotesApi.Recommendations;

public sealed record RecommendedQuote(int Id, string Author, string Text);

public sealed record QuoteRecommendations(
    int QuoteId,
    IReadOnlyList<RecommendedQuote> SameAuthor,
    ExternalQuote? External);

public static class RecommendationExtensions
{
    private const int CandidatePageSize = 100;
    private const int MaxSameAuthor = 5;

    public static IServiceCollection AddRecommendations(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var baseUrl = configuration["Recommendations:BaseUrl"]
            ?? "https://dummyjson.com/";

        // Day 22: the external quote service is wrapped in the Polly pipeline
        // (bulkhead, total timeout, retry, circuit breaker, attempt timeout).
        // The pipeline owns the timeouts, so HttpClient.Timeout is no longer
        // set to 5 s: it would cancel the call in the middle of the retries.
        services.AddHttpResilienceSettings(configuration);
        services.AddHttpClient<QuoteRecommendationClient>(client =>
                client.BaseAddress = new Uri(baseUrl))
            .AddQuotesResilienceHandler("quote-service");

        return services;
    }

    public static IEndpointRouteBuilder MapRecommendationEndpoints(
        this IEndpointRouteBuilder app)
    {
        // GET: Recommendations for a quote. One request produces EF Core spans
        // (database reads) and an HttpClient span (external quote service),
        // both nested under the custom "compute-recommendations" span.
        app.MapGet("/api/quotes/{id:int}/recommendations", async (
            int id,
            IQuoteRepository repository,
            QuoteRecommendationClient externalQuotes,
            HttpContext context,
            CancellationToken cancellationToken) =>
        {
            using var activity = QuotesTelemetry.ActivitySource.StartActivity(
                QuotesTelemetry.Spans.ComputeRecommendations);

            // Internal user id only (never an email); "anonymous" without a token.
            var userId = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value
                ?? "anonymous";
            activity?.SetTag(QuotesTelemetry.Tags.UserId, userId);
            activity?.SetTag(QuotesTelemetry.Tags.QuoteId, id);

            try
            {
                var quote = await repository.GetByIdAsync(id, cancellationToken);

                if (quote is null)
                {
                    activity?.SetTag(QuotesTelemetry.Tags.RecommendationOutcome, "not_found");
                    return Results.NotFound();
                }

                var candidates = await repository.GetPageAsync(
                    1, CandidatePageSize, cancellationToken);

                var sameAuthor = candidates
                    .Where(q => q.Id != quote.Id &&
                        string.Equals(q.Author, quote.Author, StringComparison.OrdinalIgnoreCase))
                    .Take(MaxSameAuthor)
                    .Select(q => new RecommendedQuote(q.Id, q.Author, q.Text))
                    .ToList();

                var external = await externalQuotes.GetRandomQuoteAsync(cancellationToken);

                activity?.SetTag(QuotesTelemetry.Tags.RecommendationCount, sameAuthor.Count);
                activity?.SetTag(
                    QuotesTelemetry.Tags.RecommendationExternal,
                    external is null ? "unavailable" : "ok");
                activity?.SetTag(QuotesTelemetry.Tags.RecommendationOutcome, "ok");

                return Results.Ok(new QuoteRecommendations(quote.Id, sameAuthor, external));
            }
            catch (Exception ex)
            {
                QuotesTelemetry.RecordFailure(activity, ex);
                throw;
            }
        });

        return app;
    }
}
