
USE QuotesDb;
GO

-- DAY 9: PHANTOM READ
-- Session 1 = Reader
-- Session 2 = Inserter

-- =========================================
-- EXPERIMENT A: REPRODUCE PHANTOM READ
-- =========================================

-- SESSION 1: READER
-- Execute in Tab 1

SET TRANSACTION ISOLATION LEVEL REPEATABLE READ;
GO

BEGIN TRANSACTION;

-- First range query
SELECT Id, EmployeeName, Salary
FROM dbo.IsolationDemo
WHERE Salary >= 50000
ORDER BY Id;

-- PAUSE HERE.
-- Switch to Session 2.


-- SESSION 2: INSERTER
-- Execute in Tab 2

INSERT INTO dbo.IsolationDemo
    (Id, EmployeeName, Salary, Department)
VALUES
    (4, 'David', 70000, 'Finance');
GO

-- Return to Session 1.


-- SESSION 1: READER
-- Execute the same range query again

SELECT Id, EmployeeName, Salary
FROM dbo.IsolationDemo
WHERE Salary >= 50000
ORDER BY Id;

COMMIT TRANSACTION;
GO


-- =========================================
-- EXPERIMENT B: PREVENT PHANTOM READ
-- Using SERIALIZABLE
-- =========================================

-- SESSION 1: READER
-- Execute in Tab 1

SET TRANSACTION ISOLATION LEVEL SERIALIZABLE;
GO

BEGIN TRANSACTION;

-- First range query
SELECT Id, EmployeeName, Salary
FROM dbo.IsolationDemo
WHERE Salary >= 50000
ORDER BY Id;

-- PAUSE HERE.
-- Switch to Session 2.


-- SESSION 2: INSERTER
-- Execute in Tab 2

INSERT INTO dbo.IsolationDemo
    (Id, EmployeeName, Salary, Department)
VALUES
    (5, 'Eva', 80000, 'Finance');
GO

-- The INSERT should wait while Session 1
-- holds range locks.


-- SESSION 1: READER
-- Execute in Tab 1

SELECT Id, EmployeeName, Salary
FROM dbo.IsolationDemo
WHERE Salary >= 50000
ORDER BY Id;

COMMIT TRANSACTION;
GO

-- After Session 1 commits, Session 2's INSERT
-- can finish.

SELECT Id, EmployeeName, Salary
FROM dbo.IsolationDemo
WHERE Salary >= 50000
ORDER BY Id;
GO
