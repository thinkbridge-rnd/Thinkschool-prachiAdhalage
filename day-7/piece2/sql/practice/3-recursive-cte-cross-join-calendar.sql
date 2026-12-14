-- Recursive CTE + CROSS JOIN + LEFT JOIN: a zero-filled "quotes per author per day" grid.
-- 1. Days (recursive CTE) generates the last 7 UTC dates, today included.
-- 2. CROSS JOIN pairs every author with every day (12 authors x 7 days = 84 rows).
-- 3. LEFT JOIN brings in the counts; days with no quotes stay at 0 instead of disappearing.
WITH RECURSIVE Days(Day, n) AS (
    SELECT date('now'), 1                      -- anchor: today (UTC)
    UNION ALL
    SELECT date(Day, '-1 day'), n + 1          -- recursive step: one day earlier
    FROM Days
    WHERE n < 7                                -- stop condition
),
Authors AS (
    SELECT DISTINCT Author FROM Quotes WHERE IsDeleted = 0
),
DailyCounts AS (
    SELECT Author, date(CreatedAt) AS Day, COUNT(*) AS Quotes
    FROM Quotes
    WHERE IsDeleted = 0
    GROUP BY Author, date(CreatedAt)
)
SELECT a.Author,
       d.Day,
       COALESCE(dc.Quotes, 0) AS Quotes
FROM Authors AS a
CROSS JOIN Days AS d
LEFT JOIN DailyCounts AS dc
       ON dc.Author = a.Author
      AND dc.Day = d.Day
WHERE a.Author = 'Seneca'                      -- one author shown; remove to see all 84 rows
ORDER BY a.Author, d.Day DESC;
