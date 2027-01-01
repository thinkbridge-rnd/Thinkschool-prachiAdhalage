namespace QuotesApi.Resilience;

/// <summary>
/// Day 22, Development only: a stand-in for the external quote service whose
/// behaviour can be switched at runtime, to prove the circuit breaker opens
/// under sustained failure and recovers. Point the recommendations client at it:
///   --Recommendations:BaseUrl=http://localhost:5130/api/dev/fake-quote-service/
/// Modes: healthy (200), failing (500), slow (15 s, longer than the attempt timeout).
/// "calls" counts requests that actually reached it, so you can see that an
/// open circuit stops calling the dependency.
/// </summary>
public static class FakeQuoteServiceEndpoints
{
    private static readonly string[] Modes = ["healthy", "failing", "slow"];
    private static volatile string _mode = "healthy";
    private static int _calls;

    public static IEndpointRouteBuilder MapFakeQuoteServiceEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/dev/fake-quote-service");

        group.MapGet("/quotes/random", async (CancellationToken cancellationToken) =>
        {
            Interlocked.Increment(ref _calls);

            if (_mode == "failing")
                return Results.StatusCode(StatusCodes.Status500InternalServerError);

            if (_mode == "slow")
                await Task.Delay(TimeSpan.FromSeconds(15), cancellationToken);

            return Results.Ok(new { author = "Fake Author", quote = "Served by the fake quote service." });
        });

        group.MapPost("/mode/{mode}", (string mode) =>
        {
            if (!Modes.Contains(mode))
                return Results.BadRequest($"Mode must be one of: {string.Join(", ", Modes)}.");

            _mode = mode;
            return Results.Ok(Status());
        });

        group.MapGet("/status", () => Results.Ok(Status()));

        return app;
    }

    private static object Status() => new { mode = _mode, calls = Volatile.Read(ref _calls) };
}
