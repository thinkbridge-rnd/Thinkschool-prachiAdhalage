
USE QuotesDb;
GO

BEGIN TRANSACTION;

-- First, lock Account B
UPDATE dbo.DeadlockDemo
SET Balance = Balance - 100
WHERE Id = 2;

-- Keep the first lock for 10 seconds
WAITFOR DELAY '00:00:10';

-- Now request Account A
UPDATE dbo.DeadlockDemo
SET Balance = Balance - 100
WHERE Id = 1;

COMMIT TRANSACTION;
GO