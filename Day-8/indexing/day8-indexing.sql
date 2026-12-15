

-- creating a fresh quotes table 

CREATE TABLE dbo.Quotes
(
    Id INT IDENTITY(1,1) NOT NULL,
    Author NVARCHAR(150) NOT NULL,
    Text NVARCHAR(1000) NOT NULL,
    CreatedAt DATETIME2 NOT NULL,
    IsDeleted BIT NOT NULL DEFAULT 0
);
GO

-- STEP 2: Generate 100,000 sample quotes.

;WITH Numbers AS
(
    SELECT TOP (100000)
        ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS n
    FROM sys.all_objects a
    CROSS JOIN sys.all_objects b
)
INSERT INTO dbo.Quotes (Author, Text, CreatedAt, IsDeleted)
SELECT
    CONCAT('Author ', (n % 1000) + 1),
    CONCAT('Sample quote number ', n),
    DATEADD(DAY, -(n % 3650), SYSUTCDATETIME()),
    CASE WHEN n % 10 = 0 THEN 1 ELSE 0 END
FROM Numbers;

-- Verify inserted records.

SELECT COUNT(*) AS TotalQuotes
FROM dbo.Quotes;
GO


-- STEP 3: BASELINE PERFORMANCE

SET STATISTICS IO ON;

SELECT Id, Author, Text, CreatedAt
FROM dbo.Quotes
WHERE Id = 50000;

SET STATISTICS IO OFF;
GO


--step4:create a clustered index on ID because ID is unique 
CREATE CLUSTERED INDEX IX_Quotes_Id
ON dbo.Quotes (Id);
GO


-- baseline for non clustered index 

SET STATISTICS IO ON;

SELECT Id, Author, Text, CreatedAt
FROM dbo.Quotes
WHERE Author = N'Author 42';

SET STATISTICS IO OFF;
GO

-- crating a nonclustered index on Author column for faster lookups by Author
CREATE NONCLUSTERED INDEX IX_Quotes_Author
ON dbo.Quotes (Author)
INCLUDE (Text, CreatedAt);
GO



--baseline for second nonclustered index 

SET STATISTICS IO ON;

SELECT Id, CreatedAt
FROM dbo.Quotes
WHERE CreatedAt >= '2025-01-01';

SET STATISTICS IO OFF;
GO

CREATE NONCLUSTERED INDEX IX_Quotes_CreatedAt
ON dbo.Quotes (CreatedAt);
GO


DROP INDEX IF EXISTS IX_Quotes_CreatedAt
ON dbo.Quotes;
GO

