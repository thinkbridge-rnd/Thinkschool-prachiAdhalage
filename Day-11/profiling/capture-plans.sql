-- Day 11: actual execution plans + IO/time for the two queries that
-- GET /api/authors/quotes emits. Same SQL and parameter types EF Core sends.
SET NOCOUNT ON;
DBCC DROPCLEANBUFFERS;  -- cold cache for a fair "first read" (dev container only)
SET STATISTICS IO ON;
SET STATISTICS TIME ON;

PRINT '=== Query 1: page of distinct authors (runs once per request) ===';
EXEC sp_executesql N'SELECT [q0].[Author]
FROM (
    SELECT DISTINCT [q].[Author]
    FROM [Quotes] AS [q]
    WHERE [q].[IsDeleted] = CAST(0 AS bit)
) AS [q0]
ORDER BY [q0].[Author]
OFFSET @p ROWS FETCH NEXT @p1 ROWS ONLY', N'@p int,@p1 int', @p = 0, @p1 = 20;

PRINT '=== Query 2: quotes for ONE author (runs once PER AUTHOR = the N in N+1) ===';
EXEC sp_executesql N'SELECT [q].[Id], [q].[Text]
FROM [Quotes] AS [q]
WHERE [q].[IsDeleted] = CAST(0 AS bit) AND [q].[Author] = @author
ORDER BY [q].[Id]', N'@author nvarchar(4000)', @author = N'Ada Achebe';

SET STATISTICS IO OFF;
SET STATISTICS TIME OFF;
