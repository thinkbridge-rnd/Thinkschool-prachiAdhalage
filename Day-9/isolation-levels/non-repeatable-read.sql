
USE QuotesDb;
GO

-- DAY 9: NON-REPEATABLE READ
-- Session 1 = Reader
-- Session 2 = Writer

-- =========================================
-- EXPERIMENT A: REPRODUCE NON-REPEATABLE READ
-- =========================================

-- SESSION 1: READER
-- Execute in Tab 1

SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
GO

BEGIN TRANSACTION;

-- First read
SELECT Id, EmployeeName, Salary
FROM dbo.IsolationDemo
WHERE Id = 1;

-- PAUSE HERE.
-- Switch to Session 2.


-- SESSION 2: WRITER
-- Execute in Tab 2

UPDATE dbo.IsolationDemo
SET Salary = 55000
WHERE Id = 1;
GO

-- Return to Session 1


-- SESSION 1: READER
-- Second read of the same row

SELECT Id, EmployeeName, Salary
FROM dbo.IsolationDemo
WHERE Id = 1;

COMMIT TRANSACTION;
GO


-- =========================================
-- EXPERIMENT B: PREVENT NON-REPEATABLE READ
-- Using REPEATABLE READ
-- =========================================

-- SESSION 1: READER
-- Execute in Tab 1

SET TRANSACTION ISOLATION LEVEL REPEATABLE READ;
GO

BEGIN TRANSACTION;

-- First read
SELECT Id, EmployeeName, Salary
FROM dbo.IsolationDemo
WHERE Id = 1;

-- PAUSE HERE.
-- Switch to Session 2.


-- SESSION 2: WRITER
-- Execute in Tab 2

UPDATE dbo.IsolationDemo
SET Salary = 65000
WHERE Id = 1;
GO

-- This UPDATE should wait for Session 1
-- to release its shared lock.


-- SESSION 1: READER
-- Execute in Tab 1

SELECT Id, EmployeeName, Salary
FROM dbo.IsolationDemo
WHERE Id = 1;

COMMIT TRANSACTION;
GO

-- After Session 1 commits, Session 2's UPDATE
-- can finish. Check the final value in either tab.

SELECT Id, EmployeeName, Salary
FROM dbo.IsolationDemo
WHERE Id = 1;
GO
