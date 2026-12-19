# Day 12: When to reach for Dapper

EF Core is the default. Dapper has to earn its place on hot read paths. This piece reimplements the fastest-needed read query with Dapper, compares the SQL and the timing with the EF version, and ends with the rule I'd give a teammate.

**Query:** `GET /api/authors/quotes?page={n}&size=20`, a page of authors, each with all of their quotes.
- This is the hot read path profiled on Day 11 (k6 at 10 VUs: about 119 req/s). It returns the most rows of any endpoint: 20 authors × 50 quotes = **about 1,000 rows per request**.
- The EF version is **already optimized**: Day 11 removed the N+1 and added the covering index `IX_Quotes_IsDeleted_Author (IsDeleted, Author) INCLUDE (Text)`. So this compares **EF at its best** with Dapper, not a slow query with a fast one.
- Data: SQL Server 2022, `QuotesDb_Day11_Fix`, 50,000 quotes from 1,000 authors.

The URL, validation and JSON response are unchanged. The endpoint now reads through Dapper behind a MediatR query, and the EF version is kept for comparison.

---

## 1. Both implementations

Both readers implement the same interface and return identical results:

```csharp
public interface IAuthorQuotesReader
{
    Task<IReadOnlyList<AuthorWithQuotes>> GetPageAsync(int page, int size, CancellationToken cancellationToken);
}
```

### EF Core: `QuotesApi/Authors/EfAuthorQuotesReader.cs` (the Day 11 query, unchanged)
```csharp
public sealed class EfAuthorQuotesReader : IAuthorQuotesReader
{
    private readonly QuotesDbContext _db;

    public EfAuthorQuotesReader(QuotesDbContext db) => _db = db;

    public async Task<IReadOnlyList<AuthorWithQuotes>> GetPageAsync(
        int page, int size, CancellationToken cancellationToken)
    {
        var skip = (page - 1) * size;
        var db = _db;

        // ONE round trip. The author page is written inside the lambda so it becomes
        // an IN (...) subquery and skip/size become SQL parameters. The global query
        // filter adds IsDeleted = 0 to both parts automatically.
        var rows = await db.Quotes
            .AsNoTracking()
            .Where(q => db.Quotes
                .Select(x => x.Author)
                .Distinct()
                .OrderBy(author => author)
                .Skip(skip)
                .Take(size)
                .Contains(q.Author))
            .OrderBy(q => q.Author)
            .ThenBy(q => q.Id)
            .Select(q => new AuthorQuoteRow { Author = q.Author, Id = q.Id, Text = q.Text })
            .ToListAsync(cancellationToken);

        return AuthorQuotesGrouping.Group(rows);
    }
}
```

### Dapper: `QuotesApi/Authors/DapperAuthorQuotesReader.cs`
```csharp
public sealed class DapperAuthorQuotesReader : IAuthorQuotesReader
{
    // SQL Server. IsDeleted = 0 is written by hand: Dapper knows nothing about
    // EF's global query filter. Values only go in as parameters.
    internal const string SqlServerSql = """
        SELECT q.Author, q.Id, q.Text
        FROM Quotes AS q
        WHERE q.IsDeleted = 0
          AND q.Author IN (
              SELECT DISTINCT a.Author
              FROM Quotes AS a
              WHERE a.IsDeleted = 0
              ORDER BY a.Author
              OFFSET @Skip ROWS FETCH NEXT @Take ROWS ONLY)
        ORDER BY q.Author, q.Id;
        """;

    // SQLite (the app's default local provider): the same query with LIMIT/OFFSET.
    internal const string SqliteSql = """
        SELECT q.Author, q.Id, q.Text
        FROM Quotes AS q
        WHERE q.IsDeleted = 0
          AND q.Author IN (
              SELECT DISTINCT a.Author
              FROM Quotes AS a
              WHERE a.IsDeleted = 0
              ORDER BY a.Author
              LIMIT @Take OFFSET @Skip)
        ORDER BY q.Author, q.Id;
        """;

    private readonly QuotesDbContext _db;

    public DapperAuthorQuotesReader(QuotesDbContext db) => _db = db;

    public async Task<IReadOnlyList<AuthorWithQuotes>> GetPageAsync(
        int page, int size, CancellationToken cancellationToken)
    {
        var sql = _db.Database.IsSqlServer() ? SqlServerSql : SqliteSql;

        // EF's own DbConnection: one connection string, one pool.
        // Dapper opens it if it is closed and closes it again afterwards.
        var connection = _db.Database.GetDbConnection();

        var command = new CommandDefinition(
            sql,
            new { Skip = (page - 1) * size, Take = size },
            cancellationToken: cancellationToken);

        // Maps each row onto AuthorQuoteRow by column name: no LINQ translation, no tracking.
        var rows = await connection.QueryAsync<AuthorQuoteRow>(command);

        return AuthorQuotesGrouping.Group(rows);
    }
}
```

### Shared by both: `QuotesApi/Authors/AuthorQuotesModels.cs`
```csharp
// Class with init properties, not a positional record: Dapper maps by property name and
// converts types. SQLite returns Id as Int64, which constructor mapping would reject.
public sealed class AuthorQuoteRow
{
    public string Author { get; init; } = string.Empty;
    public int Id { get; init; }
    public string Text { get; init; } = string.Empty;
}

public static class AuthorQuotesGrouping
{
    // Rows arrive sorted by Author, Id; GroupBy keeps first-seen order.
    public static IReadOnlyList<AuthorWithQuotes> Group(IEnumerable<AuthorQuoteRow> rows) =>
        rows.GroupBy(row => row.Author)
            .Select(group =>
            {
                var quotes = group.Select(row => new AuthorQuoteItem(row.Id, row.Text)).ToList();
                return new AuthorWithQuotes(group.Key, quotes.Count, quotes);
            })
            .ToList();
}
```

### Wiring (CQRS read side)
```csharp
// AuthorEndpoints.cs: validation (400) unchanged, then:
var result = await sender.Send(new GetAuthorQuotesQuery(currentPage, pageSize), cancellationToken);
return Results.Ok(result);

// GetAuthorQuotesHandler: uses whichever reader is registered
public Task<IReadOnlyList<AuthorWithQuotes>> Handle(GetAuthorQuotesQuery query, CancellationToken ct) =>
    _reader.GetPageAsync(query.Page, query.Size, ct);

// QuoteExtensions.AddInfrastructure
// Default: Dapper. Authors:Reader = Ef switches back, so k6 can measure both.
if (string.Equals(configuration["Authors:Reader"], "Ef", StringComparison.OrdinalIgnoreCase))
    services.AddScoped<IAuthorQuotesReader, EfAuthorQuotesReader>();
else
    services.AddScoped<IAuthorQuotesReader, DapperAuthorQuotesReader>();
services.AddScoped<EfAuthorQuotesReader>(); // always available for the parity test and benchmark
```
Switching the endpoint between EF and Dapper is a setting, not a code change. The endpoint, handler and response stay the same.

---

## 2. SQL comparison

**EF Core (generated)**, exactly as SQL Server cached it from the benchmark run:
```sql
-- (@skip int, @size int)
SELECT [q].[Author], [q].[Id], [q].[Text]
FROM [Quotes] AS [q]
WHERE [q].[IsDeleted] = CAST(0 AS bit) AND [q].[Author] IN (
    SELECT [q1].[Author]
    FROM (
        SELECT DISTINCT [q0].[Author]
        FROM [Quotes] AS [q0]
        WHERE [q0].[IsDeleted] = CAST(0 AS bit)
    ) AS [q1]
    ORDER BY [q1].[Author]
    OFFSET @skip ROWS FETCH NEXT @size ROWS ONLY
)
ORDER BY [q].[Author], [q].[Id]
```

**Dapper (hand-written)**
```sql
-- (@Skip int, @Take int)
SELECT q.Author, q.Id, q.Text
FROM Quotes AS q
WHERE q.IsDeleted = 0
  AND q.Author IN (
      SELECT DISTINCT a.Author
      FROM Quotes AS a
      WHERE a.IsDeleted = 0
      ORDER BY a.Author
      OFFSET @Skip ROWS FETCH NEXT @Take ROWS ONLY)
ORDER BY q.Author, q.Id;
```

| | EF Core | Dapper |
|---|---|---|
| Who writes it | EF translates the LINQ | Me, by hand |
| Round trips | 1 | 1 |
| Columns | `Author, Id, Text` (projection) | `Author, Id, Text` |
| Soft delete | `IsDeleted = CAST(0 AS bit)`, added by the global query filter | `IsDeleted = 0`, **written by hand**. If it is forgotten, deleted quotes leak. |
| Author page | `DISTINCT` in a derived table, then `ORDER BY … OFFSET/FETCH` | `SELECT DISTINCT … ORDER BY … OFFSET/FETCH` directly |
| Parameters | `@skip`, `@size` (int) | `@Skip`, `@Take` (int) |
| Providers | Any EF provider | **One string per provider** (SQL Server `OFFSET/FETCH`, SQLite `LIMIT/OFFSET`) |

**The database does the same work for both.** Measured on SQL Server with `SET STATISTICS IO`, after a warm-up, 20 authors per page:

| | EF Core | Dapper |
|---|---|---|
| Page 1: scans / logical reads | 21 / **119** | 21 / **119** |
| Page 35: scans / logical reads | 21 / **694** | 21 / **694** |
| Physical reads | 0 | 0 |
| Plan operators (from the cached plans) | Nested Loops ← Top ← Stream Aggregate ← Index Seek, + Index Seek | **same tree** |
| Index used | `IX_Quotes_IsDeleted_Author` (covering) | same |

The SQL text differs slightly (derived table, `CAST(0 AS bit)`), so SQL Server caches two separate plans. Those plans have the same shape and read the same pages, so **any timing difference comes from the .NET side**, not from the database.

---

## 3. Timing comparison

Two measurements:
- **3a. End to end (k6):** the full HTTP request, with the same script and load as Day 11. This is what a client sees.
- **3b. Data-access call only (BenchmarkDotNet):** isolates the EF vs Dapper cost and memory.

### 3a. End to end: p50 / p90 / p95 / p99 (k6)

**Method**
- Same k6 script as Day 11 (`scripts/load-authors-quotes.js`, run through Docker `grafana/k6`): random pages 1–50, 20 authors per page (about 1,000 rows per response).
- The **same Release build** was started twice, once with `Authors__Reader=Ef` and once with the default Dapper reader. Everything else was identical: SQL Server provider, the same database, EF SQL logging off, and no tracing collector running.
- Each reader got a 10 s warm-up at 5 VUs (not measured), then **1 VU for 30 s**, then **10 VUs for 60 s**. Both readers ran back to back in the same session (19 Dec 2026, 16:10–16:15), so they share the same machine state.
- **0 failed requests** and 100% `status is 200` in every run. SQL Server's plan cache confirms that the EF run executed only the EF statement (+11,872 executions) and the Dapper run only the Dapper statement (+14,027).

**10 VUs, 60 s** (the Day 11 load)

| | EF Core | Dapper | Change |
|---|---:|---:|---:|
| **p50** | 63.36 ms | **52.71 ms** | **−16.8%** |
| **p90** | 102.44 ms | **84.57 ms** | **−17.4%** |
| **p95** | 117.70 ms | **96.15 ms** | **−18.3%** |
| **p99** | 170.79 ms | **118.09 ms** | **−30.9%** |
| max | 295.10 ms | 186.54 ms | −36.8% |
| avg | 68.44 ms | 56.17 ms | −17.9% |
| **Throughput** | 145.1 req/s (8,713 req) | **176.6 req/s** (10,602 req) | **+21.7%** |

**1 VU, 30 s** (no contention)

| | EF Core | Dapper | Change |
|---|---:|---:|---:|
| **p50** | 16.10 ms | **14.63 ms** | **−9.1%** |
| **p90** | 21.26 ms | **18.77 ms** | **−11.7%** |
| **p95** | 23.28 ms | **19.95 ms** | **−14.3%** |
| **p99** | 30.20 ms | **23.54 ms** | **−22.1%** |
| max | 109.87 ms | 74.48 ms | −32.2% |
| avg | 16.63 ms | 14.56 ms | −12.4% |
| **Throughput** | 59.3 req/s (1,780 req) | **67.7 req/s** (2,032 req) | **+14.2%** |

**Reference: Day 11 "after" (EF, `Day-11/piece2/profiling/after/`)**

| Load | p50 | p90 | p95 | p99 | req/s |
|---|---:|---:|---:|---:|---:|
| 10 VUs | 76.87 ms | 125.18 ms | 145.11 ms | 214.47 ms | 119.2 |
| 1 VU | 17.35 ms | 23.73 ms | 27.00 ms | 32.07 ms | 54.4 |

Today's EF run is faster than Day 11's EF run even though it's the same query, because Day 11 exported every trace to Jaeger and ran on another day's machine state. That's why EF was **re-measured today** alongside Dapper rather than reusing Day 11's numbers: the comparison above changes only the reader.

Raw output: `profiling/k6-{ef,dapper}-{1vu,10vus}.txt` and `profiling/k6-summary-*.json`.

**What the end-to-end numbers say**
- **Dapper is faster at every percentile**: about 9–12% at p50/p90 with 1 VU, and about 17% at p50/p90 under 10 VUs.
- **The gain grows under load, and most at the tail**: p99 drops by 22% with 1 VU and **31% with 10 VUs** (171 → 118 ms). With 10 concurrent requests, EF's extra ~435 KB per call means more Gen0 GCs, and GC pauses stall all in-flight requests. Halving allocations (3b) shows up mostly in the tail.
- **Throughput +22%** at 10 VUs with the same database work: the API spends less CPU per request, so the same laptop serves more of them.

### 3b. Data-access call only (BenchmarkDotNet)

**Method:** BenchmarkDotNet measuring only the data-access call (no HTTP, no JSON). Each operation creates a fresh `DbContext`, as one request does, and reads one page of 20 authors. Page 1 is the cheapest page. Page 35 is the deep page Day 11 flagged, because `OFFSET` has to walk further. Both versions ran against the same database, with the same index and the same data. The benchmark is read-only.

```
BenchmarkDotNet v0.15.8, Windows 11 (10.0.26300.9974)
11th Gen Intel Core i5-1135G7 2.40GHz, 1 CPU, 8 logical and 4 physical cores
.NET SDK 10.0.404, .NET 10.0.15, X64 RyuJIT x86-64-v4, Release
SQL Server 2022 (Docker, same laptop), QuotesDb_Day11_Fix
```

| Method | Page | Mean | Error | StdDev | Ratio | Gen0 | Gen1 | Allocated | Alloc Ratio |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|
| **EfCore** | 1 | 7.000 ms | 0.1655 ms | 0.4775 ms | 1.00 | 171.8750 | 46.8750 | 805.41 KB | 1.00 |
| **Dapper** | 1 | **5.805 ms** | 0.0919 ms | 0.0815 ms | **0.83** | 78.1250 | 23.4375 | **369.50 KB** | **0.46** |
| **EfCore** | 35 | 15.040 ms | 0.2999 ms | 0.6831 ms | 1.00 | 156.2500 | 62.5000 | 824.37 KB | 1.00 |
| **Dapper** | 35 | **14.008 ms** | 0.2472 ms | 0.2191 ms | **0.93** | 78.1250 | 31.2500 | **379.26 KB** | **0.46** |

Full report: `Benchmarks/BenchmarkDotNet.Artifacts/results/` (`-report-github.md`, `.csv`, `.html`).

**What the benchmark says**
- **Dapper saves about 1 ms per call on both pages**: 1.20 ms on page 1 (**−17%**) and 1.03 ms on page 35 (**−7%**). The saving is the same in absolute terms because it is EF's fixed per-query cost (query pipeline, shaper, materialization), not database work.
- **The deeper the page, the less Dapper matters.** Page 35 costs about 8 ms more than page 1 for *both* versions, because `OFFSET` walks past earlier authors (119 → 694 logical reads). Dapper cannot help with that; the fix there is keyset pagination, a SQL change.
- **Dapper allocates 54% less memory** (about 370 KB vs 805 KB per call) and has less than half the Gen0 collections. Under load that means less GC pressure, which tends to show up in tail latency.
- **EF varies more** (StdDev 0.48 ms vs 0.08 ms on page 1).
- **Compare with Day 11:** fixing the query (N+1 → 1 query, scan → covering index seek) took the 10-VU p99 from **3.79 s to 214 ms (17.7×)**. Switching that already-good query to Dapper takes **another 7–17%** off the data-access call and **about 17% off p50/p90 and 31% off p99** end to end. That's worthwhile, but it's an order of magnitude smaller: most of the gain came from fixing the SQL, not from changing the ORM.

---



## 4. What dropping to Dapper cost us

1. **The soft-delete filter by hand.** The EF global query filter does not apply, so `IsDeleted = 0` appears twice in the SQL. Forgetting it would leak deleted quotes, and no compiler would notice.
2. **Provider-specific SQL.** One string for SQL Server and one for SQLite. EF did this for free.
3. **No compile-time safety.** Renaming `Quote.Author` would update the EF query and break the Dapper one only at runtime. That's why there is a parity test.
4. **A mapping gotcha.** Dapper's constructor mapping for records needs exact column types, and SQLite returns `Id` as `Int64`. The row type became a class with `init` properties.
5. **Lost EF diagnostics.** EF interceptors and EF command logging don't see the query.
6. **Two implementations to keep in sync**, or one plus a parity test.

---

## 5. The rule

> **Use EF Core by default. Drop to Dapper only for a read-only query that measurement has shown is on a hot path, and only after the SQL itself is right.** Fix the query shape and the indexes first: Dapper doesn't fix N+1, missing indexes or deep `OFFSET` paging (on Day 11, fixing the SQL cut p99 17.7×; Dapper on top of that cut it a further 31%). Reach for Dapper when a profiler or benchmark shows the remaining time and allocations are in EF's .NET work rather than in the database, typically a high-traffic read returning hundreds or thousands of rows (here, on an already-optimized query: p50/p90 −17%, p99 −31%, throughput +22% under 10 VUs, and −54% allocations per call). Keep commands, aggregates and anything that needs change tracking, domain rules or the global query filter on EF. When you do drop to Dapper, put it behind the query handler or interface so the endpoint doesn't change, write the filters (soft delete) and parameters yourself, keep a parity test against the EF version, and benchmark before and after. If the gain doesn't matter for your latency or throughput target, stay on EF.

---

## How to reproduce

**End to end (k6):** start the API with one reader, run k6, stop the API, then repeat with the other reader.
```powershell
cd C:\Users\Prachi\thinkschool\Day-12\piece2
dotnet build QuotesApi\QuotesApi.csproj -c Release
$env:Database__Provider = "SqlServer"
$env:ConnectionStrings__QuotesDbSqlServer = "Server=localhost,1433;Database=QuotesDb_Day11_Fix;User Id=sa;Password=<sa password>;TrustServerCertificate=True"
${env:Serilog__MinimumLevel__Override__Microsoft.EntityFrameworkCore.Database.Command} = "Warning"   # SQL logging off
$env:Authors__Reader = "Ef"        # "Dapper" (or unset) for the Dapper run
dotnet run --project QuotesApi -c Release --no-build --launch-profile http

# second terminal, from Day-12\piece2 (use ef-* or dapper-* names to match the reader)
Get-Content scripts\load-authors-quotes.js | docker run --rm -i -v "${PWD}\profiling:/out" -e VUS=10 -e DURATION=60s grafana/k6 run --summary-export /out/k6-summary-ef-10vus.json -
```

**Benchmark** (Release, read-only, against the Day 11 database):
```powershell
cd C:\Users\Prachi\thinkschool\Day-12\piece2\Benchmarks
$env:QUOTES_BENCH_CONNECTION = "Server=localhost,1433;Database=QuotesDb_Day11_Fix;User Id=sa;Password=<sa password>;TrustServerCertificate=True"
dotnet run -c Release
```

**Server-side comparison:** run both statements through `sp_executesql` with `SET STATISTICS IO, TIME ON`, using `@skip/@Skip = 0` for page 1 and `680` for page 35, `@size/@Take = 20`.

**Tests**
```powershell
cd C:\Users\Prachi\thinkschool\Day-12\piece2
dotnet test Quotes.Tests.Unit\Quotes.Tests.Unit.csproj
dotnet test QuotesApi.Tests\Quotes.Tests.Integration.csproj   # needs Docker (Testcontainers)
```

---

## Files (piece2, relative to piece1)

**New**
```
QuotesApi/Authors/AuthorQuotesModels.cs          response records (moved), AuthorQuoteRow, AuthorQuotesGrouping
QuotesApi/Authors/IAuthorQuotesReader.cs
QuotesApi/Authors/EfAuthorQuotesReader.cs        EF version (Day 11 query, moved unchanged)
QuotesApi/Authors/DapperAuthorQuotesReader.cs    Dapper version (SQL Server + SQLite SQL)
QuotesApi/Authors/Queries/GetAuthorQuotesQuery.cs
QuotesApi/Authors/Queries/GetAuthorQuotesHandler.cs
QuotesApi.Tests/AuthorQuotesReaderParityTests.cs
Quotes.Tests.Unit/Authors/DapperAuthorQuotesReaderSqliteTests.cs
Benchmarks/Benchmarks.csproj                     BenchmarkDotNet 0.15.8
Benchmarks/AuthorQuotesBenchmark.cs
Benchmarks/Program.cs
Benchmarks/BenchmarkDotNet.Artifacts/results/*   benchmark report
scripts/load-authors-quotes.js                   k6 script (Day 11 load, copied)
profiling/k6-*.txt, profiling/k6-summary-*.json  k6 results, EF and Dapper
DAY12-DAPPER.md
```

**Changed**
- `QuotesApi/QuotesApi.csproj`: adds `Dapper 2.1.100`.
- `QuotesApi/QuoteExtensions.cs`: registers `IAuthorQuotesReader → DapperAuthorQuotesReader` (or `EfAuthorQuotesReader` when `Authors:Reader = Ef`), plus `EfAuthorQuotesReader` by its concrete type.
- `QuotesApi/Authors/AuthorEndpoints.cs`: thin endpoint (validation, then `sender.Send(GetAuthorQuotesQuery)`).
- `QuotesApi.Tests/AuthorEndpointsTests.cs`: the EF interceptor count is removed (Dapper bypasses interceptors); the result assertions are unchanged.

**No migration.** The schema, index and response JSON are unchanged.
