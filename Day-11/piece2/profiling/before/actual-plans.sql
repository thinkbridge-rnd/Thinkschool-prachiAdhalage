-- Day 11: ACTUAL execution plans (per operator, with real row counts) for the
-- two queries GET /api/authors/quotes emits, sent exactly as EF Core sends them.
SET NOCOUNT ON;
SET STATISTICS PROFILE ON;
EXEC sp_executesql N'SELECT [q0].[Author] FROM (SELECT DISTINCT [q].[Author] FROM [Quotes] AS [q] WHERE [q].[IsDeleted] = CAST(0 AS bit)) AS [q0] ORDER BY [q0].[Author] OFFSET @p ROWS FETCH NEXT @p1 ROWS ONLY', N'@p int,@p1 int', @p = 0, @p1 = 20;
EXEC sp_executesql N'SELECT [q].[Id], [q].[Text] FROM [Quotes] AS [q] WHERE [q].[IsDeleted] = CAST(0 AS bit) AND [q].[Author] = @author ORDER BY [q].[Id]', N'@author nvarchar(4000)', @author = N'Ada Achebe';
SET STATISTICS PROFILE OFF;
