USE QuotesDb;
GO

DROP TABLE IF EXISTS dbo.DeadlockDemo;
GO

CREATE TABLE dbo.DeadlockDemo
(
    Id INT PRIMARY KEY,
    AccountName NVARCHAR(50),
    Balance INT
);
GO

INSERT INTO dbo.DeadlockDemo (Id, AccountName, Balance)
VALUES
(1, 'Account A', 1000),
(2, 'Account B', 2000);
GO

SELECT * FROM dbo.DeadlockDemo;
GO