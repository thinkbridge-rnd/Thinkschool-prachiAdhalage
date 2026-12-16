
USE QuotesDb;
GO

-- Create a separate table for isolation experiments
IF OBJECT_ID('dbo.IsolationDemo', 'U') IS NOT NULL
    DROP TABLE dbo.IsolationDemo;
GO

CREATE TABLE dbo.IsolationDemo
(
    Id INT PRIMARY KEY,
    EmployeeName NVARCHAR(100),
    Salary INT,
    Department NVARCHAR(100)
);
GO

-- Insert sample records
INSERT INTO dbo.IsolationDemo
    (Id, EmployeeName, Salary, Department)
VALUES
    (1, 'Alice', 40000, 'Engineering'),
    (2, 'Bob', 50000, 'Engineering'),
    (3, 'Charlie', 60000, 'HR');
GO

-- Verify the records
SELECT *
FROM dbo.IsolationDemo;
GO
