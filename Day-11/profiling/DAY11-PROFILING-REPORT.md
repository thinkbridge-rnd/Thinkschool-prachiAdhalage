# Day 11: Profiling a deliberately slow endpoint

**Endpoint:** `GET /api/authors/quotes?page={n}&size=20` (`QuotesApi/Authors/AuthorEndpoints.cs`).
It returns a page of authors, each with all of their quotes.

**Setup**
- SQL Server 2022 in the `day8-sql` container, database `QuotesDb_Day11`.
- 50,000 quotes from 1,000 authors (50 each), seeded through `POST /api/quotes` with `scripts/seed-quotes.py`.
- The API ran as a Release build with SQL logging off and traces exported to Jaeger.
- Load came from k6 running in Docker (`grafana/k6`), using `scripts/load-authors-quotes.js`.

The endpoint has two problems built in on purpose:
1. **N+1 queries.** It runs one query for the page of authors, then **one more query per author**.
2. **Missing index.** `Quotes.Author` is `nvarchar(max)` with no index, so every query scans the whole table.

---

## 1. Baseline latency (k6)

| Load | Requests | Throughput | p50 | p90 | p95 | **p99** | max | Errors |
|---|---|---|---|---|---|---|---|---|
| 1 VU, 30 s | 48 | 1.6 req/s | **605 ms** | 681 ms | 727 ms | **817 ms** | 842 ms | 0 % |
| 10 VUs, 60 s | 258 | 4.2 req/s | **2.09 s** | 3.49 s | 3.80 s | **4.04 s** | 4.25 s | 0 % |

Even with one user, a request takes about 0.6 s. With 10 users, p50 is 3.5× worse and p99 is about 4 s. Throughput levels off at about 4 req/s because every request makes the database do 21 full table scans, and the concurrent requests wait on each other.

Raw output: `k6-baseline-1vu.txt`, `k6-baseline-10vus.txt`, `k6-summary-1vu.json`, `k6-summary-10vus.json`.

---

## 2. The SQL it sends

Taken from SQL Server's plan cache (`sys.dm_exec_query_stats`) after the load tests. This is the exact text EF Core sent.

**Query 1: page of distinct authors (runs once per request)**
```sql
-- (@p int, @p1 int)
SELECT [q0].[Author]
FROM (
    SELECT DISTINCT [q].[Author]
    FROM [Quotes] AS [q]
    WHERE [q].[IsDeleted] = CAST(0 AS bit)
) AS [q0]
ORDER BY [q0].[Author]
OFFSET @p ROWS FETCH NEXT @p1 ROWS ONLY
```

**Query 2: quotes for ONE author (runs once per author, which is the N in N+1)**
```sql
-- (@author nvarchar(4000))
SELECT [q].[Id], [q].[Text]
FROM [Quotes] AS [q]
WHERE [q].[IsDeleted] = CAST(0 AS bit) AND [q].[Author] = @author
ORDER BY [q].[Id]
```

**Plan-cache counters after the load tests:**

| Query | Executions | Logical reads / exec | Avg elapsed under load |
|---|---|---|---|
| Per-author quotes (query 2) | **6,280** | **1,109** (the whole table) | 85 ms |
| Distinct authors (query 1) | 307 | **1,109** (the whole table) | 232 ms |

6,280 ÷ 307 ≈ **20.5 per-author queries per request**. That is the N+1: 1 + 20 = 21 round trips for one page.
The `Quotes` table is **1,109 pages** (50,001 rows), so every one of those queries reads all of it.

**Jaeger confirms it:** of the 310 traces of `GET /api/authors/quotes`, **309 contain exactly 21 database spans**. The one exception is the `size=100` smoke test, which had 101. Example trace: `7a3ed11dded3557588b06a9bb5a2fc35`.

---

## 3. Execution plans

Captured with `SET STATISTICS PROFILE ON` (actual rows per operator) and `SET STATISTICS IO, TIME ON`, sending each query exactly as EF Core does (`sp_executesql`). Script: `actual-plans.sql` and `capture-plans.sql`. You can open the graphical plans `plan-distinct-authors.sqlplan` and `plan-per-author-quotes.sqlplan` in SSMS or Azure Data Studio.

**Query 1: distinct authors**
```
ActualRows  Operator
        20  Top (OFFSET / FETCH)
        20    Sort (ORDER BY Author)
      1000      Hash Match (Aggregate on Author)      <- DISTINCT done in memory
     50000        Clustered Index Scan (PK_Quotes)    <- reads every row
Estimated cost 3.98 | logical reads 1,109 | CPU 78 ms, elapsed 83 ms
```
To return 20 author names, it reads all 50,000 rows, hashes them down to 1,000 distinct authors, sorts those, and keeps 20.

**Query 2: quotes for one author**
```
ActualRows  Operator
        50  Filter (WHERE Author = @author)           <- applied AFTER the scan
     50000    Clustered Index Scan (PK_Quotes)        <- reads every row
Estimated cost 0.88 | logical reads 1,109 | CPU 30 ms, elapsed 37 ms
```
It scans **50,000 rows to return 50** (0.1 % of the table). The `Author = @author` check is a separate **Filter** step that runs after the scan. Because `Author` is `nvarchar(max)`, SQL Server can't push the comparison into the scan, and it can't index the column at all.

**SQL Server's own missing-index suggestion** (`sys.dm_db_missing_index_details`): for query 1 it suggests an index on `(IsDeleted) INCLUDE (Author)`, used 314 times, with about 17 % estimated impact. It makes **no suggestion for query 2**, the query that runs 20 times per request. An `nvarchar(max)` column can't be an index key, so the optimizer has nothing to suggest.

---

## 4. The two biggest problems

1. **N+1 round trips (the code).** The endpoint sends 1 + N queries per request: 21 for a page of 20, 101 for a page of 100. The per-author query ran 6,280 times during the 10-VU test. Each round trip adds network latency and query overhead, and the total grows with page size. With 10 concurrent users that is about 200 queries in flight at once, which is why p50 jumps from 605 ms to 2.09 s and throughput stops at about 4 req/s.

2. **Full table scans because `Author` has no index (the schema).** `Quotes.Author` is `nvarchar(max)` and has no index, so every query is a **Clustered Index Scan of all 1,109 pages and 50,000 rows**. The per-author query reads 1,000× more rows than it returns. Per request that is 21 × 1,109 ≈ **23,300 logical reads (about 182 MB of pages touched) to return 20 authors and 1,000 quotes**. The cost grows with table size, not with result size, so the endpoint gets slower as more quotes are added.

These two problems multiply each other: N+1 makes the slow query run N times, and the missing index makes each of those runs a full table scan.

---

## How to reproduce
```bash
# from Day-11, with the API running on :5130 against QuotesDb_Day11
docker run --rm -i -v "$PWD/profiling:/out" grafana/k6 run \
  --summary-export /out/k6-summary-10vus.json - < scripts/load-authors-quotes.js
docker run --rm -i -e VUS=1 -e DURATION=30s grafana/k6 run - < scripts/load-authors-quotes.js
# plans + IO/time (copy the .sql files into the container, then run them with sqlcmd)
```
