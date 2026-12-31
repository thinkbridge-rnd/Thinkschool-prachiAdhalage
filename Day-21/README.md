# Day 21: HybridCache + stampede protection

The hot endpoint `GET /api/quotes?page=N&size=N` is cached with .NET **HybridCache**: an in-memory L1 inside the process plus **Redis** as a shared L2. When many requests miss the same key at once, they share one database query instead of running N identical ones.

**Result (20 VUs, 60 s):** database queries went from **~935/s to 0.017/s** (56,120 → 1). p99 went from **63.26 ms to 18.44 ms**. Throughput went from **935 to 3,704 req/s**.

---

## Cache wiring

### 1. Registration: L1 memory + L2 Redis (`QuotesApi/Caching/QuoteCache.cs`)

```csharp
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
```

The key includes page and size. Every list entry carries one tag, so a single call can clear them all:

```csharp
public const string ListTag = "quotes-list";

public static string ListKey(int page, int size) => $"quotes:list:page={page}:size={size}";
```

What gets cached: `Quote` has a private constructor and private setters, so it can't be deserialized from Redis. A record with the same fields is cached instead, which keeps the JSON response identical:

```csharp
public sealed record CachedQuote(
    int Id, string OwnerId, string Author, string Text, bool IsDeleted, DateTime? CreatedAt)
{
    public static CachedQuote From(Quote quote) =>
        new(quote.Id, quote.OwnerId, quote.Author, quote.Text, quote.IsDeleted, quote.CreatedAt);
}
```

### 2. `Program.cs`

```csharp
// Day 21: HybridCache (in-memory L1 + Redis L2 from ConnectionStrings:Redis)
// for GET /api/quotes. See Caching/QuoteCache.cs.
builder.Services.AddQuoteCache(builder.Configuration);

// ...after migrations and the seeder:
// Day 21: lists cached in Redis by an earlier run (before those database
// changes) are never served.
await app.InitializeQuoteCacheAsync();   // logs "L1 + Redis L2" (or a warning) and clears the tag

// Development only:
app.MapQuoteCacheDevEndpoints();         // GET /api/dev/quote-cache/stats, POST /api/dev/quote-cache/reset
```

### 3. The cached GET endpoint (`QuotesApi/QuoteExtensions.cs`)

```csharp
// Day 21: served from HybridCache (memory, then Redis). Only on a miss
// does the factory read the database; concurrent misses for the same
// key share that single read (stampede protection).
var cacheKey = QuoteCache.ListKey(currentPage, pageSize);
stats.RecordRequest();

var quotes = await cache.GetOrCreateAsync(
    cacheKey,
    async token =>
    {
        stats.RecordDatabaseRead(cacheKey);
        var fromDatabase = await repository.GetPageAsync(currentPage, pageSize, token);
        return fromDatabase.Select(CachedQuote.From).ToList();
    },
    tags: [QuoteCache.ListTag],
    cancellationToken: cancellationToken);

return (IResult)Results.Ok(quotes);
```

The existing `IQuoteRepository.GetPageAsync` is still the only code that reads quotes. There's no new repository, DbContext or cache abstraction.

### 4. Invalidation on writes (POST and DELETE)

```csharp
// POST /api/quotes, after the quote (and its outbox event) is saved:
// Day 21: the cached pages are now out of date. Not cancellable: the
// quote is already saved, so the cache must be cleared regardless.
await cache.RemoveByTagAsync(QuoteCache.ListTag, CancellationToken.None);

// DELETE /api/quotes/{id}, after the soft delete succeeds:
// Day 21: the list shows IsDeleted, so cached pages are out of date.
await cache.RemoveByTagAsync(QuoteCache.ListTag, CancellationToken.None);
```

### 5. Counters (hit rate and database load)

```csharp
public void RecordRequest() => Interlocked.Increment(ref _requests);

public void RecordDatabaseRead(string cacheKey)
{
    Interlocked.Increment(ref _databaseReads);
    logger.LogInformation("Quote list cache miss for {CacheKey}: reading the database", cacheKey);
}
// cacheHits = requests - databaseReads, exposed at GET /api/dev/quote-cache/stats
```

### Request flow

```
GET /api/quotes?page=1&size=10      key "quotes:list:page=1:size=10", tag "quotes-list"
  ├─ L1 memory hit   -> return              (no network, no DB)
  ├─ L2 Redis hit    -> fill L1, return     (no DB)
  └─ miss            -> ONE repository.GetPageAsync, shared by all concurrent callers
                        -> store in Redis + memory -> return
POST / DELETE quote  -> RemoveByTagAsync("quotes-list") -> next GET reads the DB again
```

---

## Stampede protection under concurrency

`HybridCache.GetOrCreateAsync` coalesces concurrent calls for the **same key**. The first caller that misses runs the factory. Every other caller for that key waits on the same in-flight task, so the database is queried once. The endpoint needs no locks or semaphores for this.

**Test 1: 50 concurrent requests for one cold key** (cache reset first):

```bash
curl -s -X POST http://localhost:5199/api/dev/quote-cache/reset
seq 50 | xargs -P 50 -I{} curl -s -o /dev/null -w '%{http_code}\n' \
  "http://localhost:5199/api/quotes?page=2&size=5" | sort | uniq -c
curl -s http://localhost:5199/api/dev/quote-cache/stats
```

```
{"requests":0,"databaseReads":0,"cacheHits":0,"hitRatePercent":0}
     50 200
{"requests":50,"databaseReads":1,"cacheHits":49,"hitRatePercent":98}
cache-miss log lines for that key: 1
repository DB reads for page 2:    1
```

**50 concurrent requests → 1 database query.** Without coalescing it would be 50.

**Test 2: k6 cold start.** `cache.js` empties the cache in `setup()`, so all 20 VUs miss together in the first moment. The whole 60-second run made **1** database read (see below).

**Redis L2 holds the entries:**

```
QuotesApi:__MSFT_HCT__quotes-list        <- tag invalidation marker
QuotesApi:quotes:list:page=2:size=5
QuotesApi:quotes:list:page=1:size=10
```

**Invalidation (no stale data):**

| Step | Result |
|---|---|
| GET page 3 (cached, empty) | 0 items |
| POST new quote 22 → GET page 3 | quote 22 appears immediately |
| DELETE quote 22 → GET page 3 | quote 22 gone immediately (soft-delete filter), 1 fresh DB read |

---

## Load test: before vs after

Both runs: `GET /api/quotes?page=1&size=10`, **20 VUs, 60 s**. They ran one after the other on the same machine with identical settings (port 5199, Development, a fresh SQLite database seeded with 21 quotes).
- **Before** = the existing build (no cache), using `baseline.js` with only the port changed.
- **After** = the new build, using `cache.js`.

Before, DB queries are counted from the repository's per-query log line. After, they come from `QuoteCacheStats`.

| Metric | Before (no cache) | After (HybridCache + Redis) | Change |
|---|---|---|---|
| **DB queries / sec** | **~935** (56,120 in 60 s, one per request) | **0.017** (1 in 60 s) | **−99.998%** |
| **p99 latency** | **63.26 ms** | **18.44 ms** | **−71%** |
| p95 latency | 40.47 ms | 9.95 ms | −75% |
| p90 latency | 32.81 ms | 7.54 ms | −77% |
| Median | 18.72 ms | 3.59 ms | −81% |
| Avg latency | 20.88 ms | 4.64 ms | −78% |
| Max | 153.64 ms | 565.17 ms (the one cold miss) | |
| Requests | 56,119 | 222,555 | |
| Throughput | 935.1 req/s | 3,703.7 req/s | **~3.96x** |
| Failures | 0% | 0% | |
| Cache hit rate | n/a | **100%** (222,552 of 222,553) | |

k6 teardown output from the after run:

```
cache stats: {"requests":222553,"databaseReads":1,"cacheHits":222552,"hitRatePercent":100}
database reads per second: 0.017
```

### The recorded baseline

| Run | Requests | Avg | p95 | Throughput |
|---|---|---|---|---|
| Recorded baseline (`baseline.js` on 5130, earlier) | 1,112 | 1.08 s | 1.29 s | ~18.5 req/s |
| `baseline.js` re-run on the 5130 instance (old build) | 292 | 4.21 s | 5.18 s | 4.7 req/s |
| Same old build on 5199 (the "before" above) | 56,119 | 20.88 ms | 40.47 ms | 935 req/s |

The 5130 instance is much slower than the same build on 5199. A likely cause, not verified: the `http` launch profile exports traces to `localhost:4317`, where nothing is listening. Because of that, the before/after comparison uses the controlled 5199 runs. The recorded baseline was not changed.

### Tests

| Suite | Result |
|---|---|
| Unit (`Quotes.Tests.Unit`) | 222 / 222 passed |
| Integration (`QuotesApi.Tests`, SQL Server via Testcontainers) | 168 / 169 passed |

The one failure, `EfCoreSqlCommands_OutsideDevelopment_AreNotLogged`, isn't related to caching. An uncommitted `appsettings.json` edit adds `"Microsoft.EntityFrameworkCore.Database.Command": "Information"`, which logs SQL in every environment, and that test forbids it outside Development.

---

## After-cache k6 test (`QuotesApi/cache.js`)

```javascript
import http from 'k6/http';
import { check } from 'k6';

const BASE_URL = __ENV.BASE_URL || 'http://localhost:5130';

export const options = {
  summaryTrendStats: ['avg', 'min', 'med', 'max', 'p(90)', 'p(95)', 'p(99)'],
  scenarios: {
    cached: { executor: 'constant-vus', vus: 20, duration: '60s' },
  },
};

export function setup() {
  // cold start: counters zeroed, cache empty
  const reset = http.post(`${BASE_URL}/api/dev/quote-cache/reset`);
  check(reset, { 'cache reset': (r) => r.status === 200 });
  return { startedAt: Date.now() };
}

export default function () {
  const response = http.get(`${BASE_URL}/api/quotes?page=1&size=10`);
  check(response, {
    'status is 200': (r) => r.status === 200,
    'body is a JSON array': (r) => Array.isArray(r.json()),
  });
}

export function teardown(data) {
  const seconds = (Date.now() - data.startedAt) / 1000;
  const stats = http.get(`${BASE_URL}/api/dev/quote-cache/stats`).json();
  console.log(`cache stats: ${JSON.stringify(stats)}`);
  console.log(`database reads per second: ${(stats.databaseReads / seconds).toFixed(3)}`);
}
```

---

## How to run

```powershell
# Redis
docker run -d --name quotes-redis -p 6379:6379 redis:latest   # first time
docker start quotes-redis                                     # later
docker exec quotes-redis redis-cli ping                       # PONG

# Redis connection string (User Secrets, never committed)
cd Day-21\QuotesApi\QuotesApi
dotnet user-secrets set "ConnectionStrings:Redis" "localhost:6379"

# API (http://localhost:5130, Development)
dotnet run --launch-profile http
# startup log: "Quote list cache: in-memory L1 + Redis L2."

# load tests
k6 run baseline.js                                   # unchanged baseline
k6 run cache.js                                      # after-cache
k6 run -e BASE_URL=http://localhost:5199 cache.js    # another port

# inspect
curl http://localhost:5130/api/dev/quote-cache/stats
docker exec quotes-redis redis-cli --scan --pattern "QuotesApi:*"
```

If `ConnectionStrings:Redis` isn't set, the API logs a **warning** and uses the in-memory cache only. It never switches to another store without saying so.

---

## Files changed

| File | Change |
|---|---|
| `QuotesApi/Caching/QuoteCache.cs` (new) | `CachedQuote`, `QuoteCacheStats`, `AddQuoteCache`, `InitializeQuoteCacheAsync`, dev endpoints |
| `QuotesApi/QuoteExtensions.cs` | GET reads through `GetOrCreateAsync`; POST and DELETE call `RemoveByTagAsync` |
| `QuotesApi/Program.cs` | registration, startup invalidation, dev endpoints |
| `QuotesApi.Tests/TestWebApplicationFactory.cs` | `ConnectionStrings:Redis = ""` so tests never use the developer's Redis |
| `QuotesApi/cache.js` (new) | after-cache k6 test |

## Limitations

- **Multiple instances:** another instance may serve its in-memory copy for up to 1 minute after an invalidation. HybridCache has no backplane.
- **Writes outside the API** (manual SQL, other services) don't invalidate the cache. Entries stay stale for up to 5 minutes. Startup always invalidates.
- **Coarse invalidation:** any create or delete clears every cached page. That's simple and safe, but the hit rate drops if writes are frequent.
- **Stampede protection is per process.** Two instances missing at the same time run 2 queries, not N.
- **Redis down:** not tested. HybridCache treats L2 errors as misses, but each call can wait for the Redis connect timeout.
- **One machine, Development logging, SQLite.** Absolute numbers will differ elsewhere. The ratios and the DB-query reduction are the result.
