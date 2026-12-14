-- Day 7 task 1: each author with their quote count and their most-recent quote.
-- One statement, built from CTEs (no correlated subquery in the SELECT).
-- Dialect: SQLite (day-7/piece1/QuotesApi/quotes.db). SQL Server version below.

WITH ActiveQuotes AS (
    -- Raw SQL bypasses EF Core's soft-delete query filter, so filter here once.
    SELECT Id, Author, Text, CreatedAt
    FROM Quotes
    WHERE IsDeleted = 0
),
AuthorCounts AS (
    SELECT Author, COUNT(*) AS QuoteCount
    FROM ActiveQuotes
    GROUP BY Author
),
RankedQuotes AS (
    -- rn = 1 is each author's newest quote; Id breaks a tie on equal timestamps.
    SELECT Author,
           Text,
           CreatedAt,
           ROW_NUMBER() OVER (
               PARTITION BY Author
               ORDER BY CreatedAt DESC, Id DESC
           ) AS rn
    FROM ActiveQuotes
)
SELECT c.Author,
       c.QuoteCount,
       r.Text      AS MostRecentQuote,
       r.CreatedAt AS MostRecentAtUtc
FROM AuthorCounts AS c
INNER JOIN RankedQuotes AS r
        ON r.Author = c.Author
       AND r.rn = 1
ORDER BY c.QuoteCount DESC, c.Author
LIMIT 10;

-- SQL Server / Azure SQL: identical CTEs, then replace the last two lines with
--   SELECT TOP (10) c.Author, ...  ... ORDER BY c.QuoteCount DESC, c.Author;
