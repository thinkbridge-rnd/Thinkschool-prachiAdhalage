-- Day 7 task 2: per author, each quote with a running count and the gap in
-- days since that author's previous quote (LAG).
-- Dialect: SQLite (day-7/piece2/QuotesApi/quotes.db). SQL Server version below.
-- Data: the original quotes (all created today) plus the historical quotes from
-- QuotesApi/Seed/quotes-seed.json (dotnet run -- --Seed:Enabled=true).

WITH ActiveQuotes AS (
    -- Raw SQL bypasses EF Core's soft-delete query filter, so filter here once.
    SELECT Id, Author, Text, CreatedAt
    FROM Quotes
    WHERE IsDeleted = 0
),
Sequenced AS (
    SELECT Author,
           Id,
           Text,
           CreatedAt,
           -- ROWS (not the default RANGE): two quotes with the same timestamp
           -- still get counts 2 and 3 instead of both getting 3.
           COUNT(*) OVER (
               PARTITION BY Author
               ORDER BY CreatedAt, Id
               ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW
           ) AS RunningCount,
           -- NULL for each author's first quote: there is no previous one.
           LAG(CreatedAt) OVER (
               PARTITION BY Author
               ORDER BY CreatedAt, Id
           ) AS PreviousAt
    FROM ActiveQuotes
)
SELECT Author,
       RunningCount,
       date(CreatedAt) AS QuoteDateUtc,
       -- Calendar days between the two UTC dates (23:30 -> 00:30 next day = 1).
       CAST(julianday(date(CreatedAt)) - julianday(date(PreviousAt)) AS INTEGER)
           AS GapDays,
       Text
FROM Sequenced
ORDER BY Author, RunningCount;

