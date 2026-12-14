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

-- SQL Server / Azure SQL: identical CTEs; in the final SELECT use
--   CAST(CreatedAt AS date)               AS QuoteDateUtc,
--   DATEDIFF(day, PreviousAt, CreatedAt)  AS GapDays,
-- (DATEDIFF(day, ...) counts midnight boundaries, i.e. calendar days, same as above.)


-- ---------------------------------------------------------------------------
-- Practice: the other window functions from the brief, on the same data.
-- ---------------------------------------------------------------------------

-- ROW_NUMBER vs RANK vs LEAD, per author by day.
-- Marcus Aurelius has two quotes at the same instant (2026-08-01 05:00 UTC):
-- ROW_NUMBER gives them 2 and 3, RANK gives both 2 (and skips 3).
-- LEAD looks forward: days until the author's next quote (NULL on the latest).
WITH ActiveQuotes AS (
    SELECT Id, Author, Text, CreatedAt
    FROM Quotes
    WHERE IsDeleted = 0
)
SELECT Author,
       date(CreatedAt) AS QuoteDateUtc,
       ROW_NUMBER() OVER (PARTITION BY Author ORDER BY CreatedAt, Id) AS RowNum,
       RANK()       OVER (PARTITION BY Author ORDER BY CreatedAt)     AS RankByTime,
       CAST(julianday(date(LEAD(CreatedAt) OVER (PARTITION BY Author ORDER BY CreatedAt, Id)))
            - julianday(date(CreatedAt)) AS INTEGER)                  AS DaysUntilNext,
       Text
FROM ActiveQuotes
WHERE Author = 'Marcus Aurelius'
ORDER BY RowNum;

-- Running total with SUM() OVER: quotes per month, and the total so far.
-- SUM(COUNT(*)) works because window functions run after GROUP BY.
SELECT strftime('%Y-%m', CreatedAt)                           AS MonthUtc,
       COUNT(*)                                               AS QuotesThisMonth,
       SUM(COUNT(*)) OVER (ORDER BY strftime('%Y-%m', CreatedAt)
                           ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW)
                                                              AS RunningTotal
FROM Quotes
WHERE IsDeleted = 0
GROUP BY strftime('%Y-%m', CreatedAt)
ORDER BY MonthUtc;
