
USE QuotesDb;
GO

-- DAY 9: DIRTY READ
-- Session 1 = Writer
-- Session 2 = Reader

-- =========================================
-- SESSION 1: WRITER
-- Execute in Tab 1 (Day8-Docker-SQL)
-- =========================================

BEGIN TRANSACTION;

UPDATE dbo.IsolationDemo
SET Salary = 60000
WHERE Id = 1;

SELECT Id, EmployeeName, Salary
FROM dbo.IsolationDemo
WHERE Id = 1;

-- STOP HERE.
-- Do not commit or rollback yet.


-- =========================================
-- SESSION 2: READER
-- Execute in Tab 2 (Day9-Session2)
-- =========================================

SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;
GO

SELECT Id, EmployeeName, Salary
FROM dbo.IsolationDemo
WHERE Id = 1;
GO


-- =========================================
-- SESSION 1: ROLLBACK
-- Execute in Tab 1 after Session 2 reads
-- =========================================

ROLLBACK TRANSACTION;
GO

-- Verify original value
SELECT Id, EmployeeName, Salary
FROM dbo.IsolationDemo
WHERE Id = 1;
GO




