USE QuotesDb;
GO

BEGIN TRANSACTION;

-- Lock Account A first
UPDATE dbo.DeadlockDemo
SET Balance = Balance - 100
WHERE Id = 1;

WAITFOR DELAY '00:00:10';

-- Then lock Account B
UPDATE dbo.DeadlockDemo
SET Balance = Balance - 100
WHERE Id = 2;

COMMIT TRANSACTION;
GO