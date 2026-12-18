-- Day 11 fix: ACTUAL execution plan (per operator, real row counts) and IO/time
-- for the single query GET /api/authors/quotes now emits, sent exactly as EF
-- Core sends it. Page 1 (@skip = 0) and a deep page (@skip = 680, page 35).
SET NOCOUNT ON;
SET STATISTICS IO ON;
SET STATISTICS TIME ON;
SET STATISTICS PROFILE ON;
DECLARE @sql nvarchar(max) = N'SELECT [q].[Author], [q].[Id], [q].[Text]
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
ORDER BY [q].[Author], [q].[Id]';
PRINT '=== page 1 (@skip = 0) ===';
EXEC sp_executesql @sql, N'@skip int,@pageSize int', @skip = 0, @pageSize = 20;
PRINT '=== page 35 (@skip = 680) ===';
EXEC sp_executesql @sql, N'@skip int,@pageSize int', @skip = 680, @pageSize = 20;
SET STATISTICS PROFILE OFF;
SET STATISTICS TIME OFF;
SET STATISTICS IO OFF;
