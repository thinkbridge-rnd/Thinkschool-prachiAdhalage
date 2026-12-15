DROP INDEX IF EXISTS IX_Quotes_Author
ON dbo.Quotes;
GO
---- nonclustered before include    
CREATE NONCLUSTERED INDEX IX_Quotes_Author
ON dbo.Quotes (Author);
GO

---------baseline example 
SET STATISTICS IO ON;

SELECT Id, Author, Text, CreatedAt
FROM dbo.Quotes
WHERE Author = N'Author 42';

SET STATISTICS IO OFF;
GO

------- after including columns
DROP INDEX IX_Quotes_Author
ON dbo.Quotes;
GO

CREATE NONCLUSTERED INDEX IX_Quotes_Author
ON dbo.Quotes (Author)
INCLUDE (Text, CreatedAt);
GO