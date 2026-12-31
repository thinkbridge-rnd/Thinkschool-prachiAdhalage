using Microsoft.Extensions.Caching.Hybrid;
using QuotesApi.Models;

namespace QuotesApi.Caching;

// Day 21: HybridCache for GET /api/quotes?page=N&size=N.
//   L1 = in-memory cache inside this process (always on).
//   L2 = Redis (ConnectionStrings:Redis), shared by every API instance.
// GetOrCreateAsync also gives stampede protection: concurrent requests for the
// same missing key wait for ONE database read instead of each running their own.

/// <summary>
/// The cached form of a quote. Quote has a private constructor and private
/// setters, so it cannot be read back from Redis; this record can. It has the
/// same JSON shape as Quote, so the API response does not change.
/// </summary>
public sealed record CachedQuote(
    int Id,
    string OwnerId,
    string Author,
    string Text,
    bool IsDeleted,
    DateTime? CreatedAt)
{
    public static CachedQuote From(Quote quote) =>
        new(quote.Id, quote.OwnerId, quote.Author, quote.Text, quote.IsDeleted, quote.CreatedAt);
}

/// <summary>
/// Counts GET /api/quotes requests and the database reads they caused, to show
/// the hit rate and the database load reduction. Singleton, thread-safe.
/// </summary>
public sealed class QuoteCacheStats(ILogger<QuoteCacheStats> logger)
{
    private long _requests;
    private long _databaseReads;

    public void RecordRequest() => Interlocked.Increment(ref _requests);

    public void RecordDatabaseRead(string cacheKey)
    {
        Interlocked.Increment(ref _databaseReads);
        logger.LogInformation("Quote list cache miss for {CacheKey}: reading the database", cacheKey);
    }

    public void Reset()
    {
        Interlocked.Exchange(ref _requests, 0);
        Interlocked.Exchange(ref _databaseReads, 0);
    }

    public object Snapshot()
    {
        var requests = Interlocked.Read(ref _requests);
        var databaseReads = Interlocked.Read(ref _databaseReads);
        var cacheHits = requests - databaseReads;

        return new
        {
            requests,
            databaseReads,
            cacheHits,
            hitRatePercent = requests == 0 ? 0 : Math.Round(cacheHits * 100.0 / requests, 2)
        };
    }
}

public static class QuoteCache
{
    // Every quote-list entry carries this tag, so one call removes all pages.
    public const string ListTag = "quotes-list";

    public static string ListKey(int page, int size) => $"quotes:list:page={page}:size={size}";

    public static IServiceCollection AddQuoteCache(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        // Redis is the L2 cache. The connection string comes from configuration
        // (User Secrets locally, an environment variable / Key Vault in Azure),
        // never from a committed file. HybridCache uses the registered
        // IDistributedCache automatically.
        var redis = configuration.GetConnectionString("Redis");
        if (!string.IsNullOrWhiteSpace(redis))
        {
            services.AddStackExchangeRedisCache(options =>
            {
                options.Configuration = redis;
                options.InstanceName = "QuotesApi:";
            });
        }

        services.AddHybridCache(options =>
        {
            options.DefaultEntryOptions = new HybridCacheEntryOptions
            {
                // Redis copy: 5 minutes. In-memory copy: 1 minute, so an instance
                // that missed an invalidation is stale for at most 1 minute.
                Expiration = TimeSpan.FromMinutes(5),
                LocalCacheExpiration = TimeSpan.FromMinutes(1)
            };
        });

        services.AddSingleton<QuoteCacheStats>();
        return services;
    }

    /// <summary>
    /// Logs which cache layers are active and drops quote lists cached by an
    /// earlier run (Redis outlives the API, and the database may have changed
    /// in between, e.g. by the startup seeder).
    /// </summary>
    public static async Task InitializeQuoteCacheAsync(this WebApplication app)
    {
        if (string.IsNullOrWhiteSpace(app.Configuration.GetConnectionString("Redis")))
            app.Logger.LogWarning(
                "ConnectionStrings:Redis is not set: quote lists use the in-memory cache only (no Redis L2).");
        else
            app.Logger.LogInformation("Quote list cache: in-memory L1 + Redis L2.");

        await app.Services.GetRequiredService<HybridCache>().RemoveByTagAsync(ListTag);
    }

    /// <summary>Development only: read or reset the counters (used by the k6 test).</summary>
    public static IEndpointRouteBuilder MapQuoteCacheDevEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/dev/quote-cache/stats", (QuoteCacheStats stats) => Results.Ok(stats.Snapshot()));

        // Zero the counters and empty the quote-list cache, so a test starts cold.
        app.MapPost("/api/dev/quote-cache/reset", async (QuoteCacheStats stats, HybridCache cache) =>
        {
            await cache.RemoveByTagAsync(ListTag);
            stats.Reset();
            return Results.Ok(stats.Snapshot());
        });

        return app;
    }
}
