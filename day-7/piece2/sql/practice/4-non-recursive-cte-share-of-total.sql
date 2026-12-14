-- Non-recursive CTE reused twice + CROSS JOIN with a one-row CTE:
-- each author's share of all active quotes.
WITH Active AS (
    SELECT Author FROM Quotes WHERE IsDeleted = 0
),
Total AS (
    SELECT COUNT(*) AS AllQuotes FROM Active
)
SELECT a.Author,
       COUNT(*) AS Quotes,
       ROUND(100.0 * COUNT(*) / t.AllQuotes, 1) AS PercentOfAll
FROM Active AS a
CROSS JOIN Total AS t
GROUP BY a.Author, t.AllQuotes
ORDER BY Quotes DESC, a.Author
LIMIT 5;
