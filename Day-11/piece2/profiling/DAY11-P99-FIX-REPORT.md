# Day 11: Drop p99 by 10×

**Endpoint:** `GET /api/authors/quotes?page={n}&size=20`. The URL, validation and JSON response are unchanged. The fixed version returns **byte-identical** responses (checked for pages 1 and 37: `before/response-page*.json` and `after/response-page*.json`).

**Same load before and after**
- Same k6 script (`scripts/load-authors-quotes.js`), run through Docker (`grafana/k6`), with random pages 1–50 and 20 authors per page.
- Same data: 50,000 quotes from 1,000 authors. The fix runs on `QuotesDb_Day11_Fix`, a backup/restore copy of `QuotesDb_Day11`.
- Same API settings: Release build, Development, SQL Server, Jaeger tracing on, SQL logging off.
- "Before" was re-run in the same session right before "after", so both share the same machine state.

---

## 1. Before / after p99

| Load | | Before | After | Improvement |
|---|---|---|---|---|
| **10 VUs, 60 s** | **p99** | **3.79 s** | **214 ms** | **17.7×** |
| | p95 | 3.46 s | 145 ms | 23.9× |
| | p50 | 1.97 s | 77 ms | 25.6× |
| | max | 3.94 s | 319 ms | 12.4× |
| | throughput | 4.5 req/s (277 req) | 119 req/s (7,159 req) | 26× |
| **1 VU, 30 s** | **p99** | **728 ms** | **32 ms** | **22.7×** |
| | p50 | 611 ms | 17 ms | 35× |
| | throughput | 1.6 req/s | 54 req/s | 34× |
| Both | errors | 0 % | 0 % | |

Compared with the original Day 11 baseline (10-VU p99 **4.04 s**, in `Day-11/profiling/`), the improvement is **18.9×**. The ≥10× target is met.

Raw output:
- `before/k6-*.txt` and `before/k6-summary-*.json`
- `after/k6-*.txt` and `after/k6-summary-*.json`

---

## 2. Changes made

| File | Change |
|---|---|
| `QuotesApi/Authors/AuthorEndpoints.cs` | **N+1 removed with a projection.** It used to run one query per author in a loop. Now it runs **one query**: the page of authors is a subquery inside `Where(...)` (SQL `IN (SELECT ... OFFSET/FETCH)`), and `.Select(q => new { q.Author, q.Id, q.Text })` projects only the three columns needed, untracked. Rows come back ordered by `Author, Id` and are grouped in memory into the same response. Because the subquery is written inside the lambda, `skip` and `pageSize` are sent as SQL parameters. (Include with split queries wasn't an option: there is no `Author` entity to `Include`, because the author is a column on `Quote`.) |
| `QuotesApi/QuotesDbContext.cs` | `Author` limited to `HasMaxLength(Quote.MaxAuthorLength)` (200), because `nvarchar(max)` can't be an index key. New index `IX_Quotes_IsDeleted_Author` on `(IsDeleted, Author)` **INCLUDE (Text)**. |
| `QuotesApi.Tests/SqlServerMigrations/20261218105031_AddQuoteAuthorIndex.cs` (+ Designer, snapshot) | SQL Server migration: `ALTER COLUMN Author nvarchar(200)` and `CREATE INDEX ... INCLUDE (Text)` |
| `QuotesApi/Migrations/20261218105037_AddQuoteAuthorIndex.cs` (+ Designer, snapshot) | SQLite migration: the same index (SQLite has no INCLUDE or length limits) |
| `QuotesApi.Tests/AuthorEndpointsTests.cs` | New integration tests. They check grouping, paging, ordering and soft-delete, assert **exactly 1 SQL command** per request (as a guard against N+1 coming back), and check that bad paging returns 400. |

**Why `(IsDeleted, Author) INCLUDE (Text)` is the right index**
- Every query filters `IsDeleted = 0`, because of the soft-delete query filter.
- **Author page:** the index is already sorted by `Author`. DISTINCT becomes a Stream Aggregate on ordered rows, so no hash and no sort, and it stops once the page is full.
- **Quotes for each page author:** an Index Seek on `IsDeleted = 0 AND Author = x`.
  - `Id` is already in the index, because it's the clustered key.
  - `INCLUDE (Text)` makes the index **covering**, so the query never touches the main table.
  - Rows come out already sorted by `Author, Id`, so no Sort is needed.

### What didn't work first (attempt 1, k6 results kept in `after-attempt1-no-include/`)
The first version had the index **without** `INCLUDE (Text)`, and the subquery was built as a separate `IQueryable` variable.

| | Attempt 1 | Final |
|---|---|---|
| 10-VU p99 | 389 ms (**9.7×** vs 3.79 s, below target) | **214 ms (17.7×)** |
| 1-VU p99 | 59 ms | **32 ms** |
| Quotes part of the plan | **Clustered Index Scan of all 50,000 rows + Hash Join + Sort**. Without `Text` in the index, the optimizer judged ~1,000 key lookups more expensive than one full scan. | 20 small Index Seeks, no Sort |
| Plans in cache | **51**. EF inlined `OFFSET 220` / `OFFSET 680` as constants, so every page compiled its own plan. | **1** (`@skip`, `@pageSize`) |
| Avg CPU per query | ~100 ms | 27 ms |

---

## 3. SQL before / after

**Before: 21 queries per request** (1 + one per author)
```sql
-- 1x per request
SELECT [q0].[Author] FROM (SELECT DISTINCT [q].[Author] FROM [Quotes] AS [q]
  WHERE [q].[IsDeleted] = CAST(0 AS bit)) AS [q0]
ORDER BY [q0].[Author] OFFSET @p ROWS FETCH NEXT @p1 ROWS ONLY

-- 20x per request (N+1), @author nvarchar(4000)
SELECT [q].[Id], [q].[Text] FROM [Quotes] AS [q]
WHERE [q].[IsDeleted] = CAST(0 AS bit) AND [q].[Author] = @author ORDER BY [q].[Id]
```

**After: 1 query per request** (from SQL Server's plan cache)
```sql
-- (@skip int, @pageSize int)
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
    OFFSET @skip ROWS FETCH NEXT @pageSize ROWS ONLY
)
ORDER BY [q].[Author], [q].[Id]
```

| | Before | After |
|---|---|---|
| SQL queries per request | 21 | **1** (plan cache: 8,759 executions, 1 cached plan; Jaeger: 1,000 of 1,000 sampled traces have exactly 1 DB span, e.g. `3043c9375df465ecc98d71fa2aac975e`) |
| Logical reads per request | 21 × 1,109 ≈ **23,300** | **532** on average across all pages (page 1: **119**, page 35: 694) |
| Table scans | 21 full scans of 50,000 rows | **0** |

---

## 4. Execution plans before / after

**Before: query 1 (distinct authors)**: `before/execution-plans.txt`, `before/plan-distinct-authors.sqlplan`
```
ActualRows  Operator
        20  Top (OFFSET/FETCH)
        20    Sort (ORDER BY Author)
      1000      Hash Match (Aggregate)
     50000        Clustered Index Scan (PK_Quotes)       <- whole table
logical reads 1,109 | CPU 78 ms
```

**Before: query 2 (quotes for ONE author, ×20 per request)**: `before/plan-per-author-quotes.sqlplan`
```
ActualRows  Operator
        50  Filter (Author = @author)                   <- applied after the scan
     50000    Clustered Index Scan (PK_Quotes)           <- whole table, to return 50 rows
logical reads 1,109 | CPU 30 ms   (x20 per request)
```

**After: the single query** (`after/execution-plans.txt`, `after/plan-authors-quotes-single-query.sqlplan`)
```
page 1 (@skip = 0)
ActualRows Execs  Operator
      1000     1  Nested Loops (Inner Join)
        20     1    Top (OFFSET @skip, FETCH @pageSize)
        20     1      Stream Aggregate (GROUP BY Author)          <- DISTINCT on ordered rows
      1001     1        Index Seek IX_Quotes_IsDeleted_Author     <- IsDeleted = 0, ORDERED; stops early
      1000    20    Index Seek IX_Quotes_IsDeleted_Author         <- IsDeleted = 0 AND Author = page author
logical reads 119 | CPU 1 ms | no Sort, no Hash, no Clustered Index Scan, no missing-index hint

page 35 (@skip = 680)
     35001     1        Index Seek (ordered)                      <- OFFSET walks past 680 authors
logical reads 694 | CPU 10 ms
```

---

## 5. What's left
- **Deep pages still cost more.** `OFFSET` has to walk past every earlier author: page 35 reads 694 pages, compared with 119 for page 1. Keyset pagination (`WHERE Author > @lastAuthor`) would make every page cost the same, but it changes the API contract, so it's out of scope here.
- **The index stores a copy of `Text`.** Index size is 854 pages vs 962 for the table. That's the cost of the covering index; it pays for itself here because the endpoint's whole result comes from the index.
- **The 10-VU p50 (77 ms) is higher than a single request (17 ms).** k6, Docker, the API and SQL Server all share one laptop, so these numbers are relative, not production figures.
