# Day 9 — Isolation Levels and Read Anomalies

## 1. Objective

The objective of this assignment was to understand SQL Server transaction isolation levels by reproducing three read anomalies using two independent database sessions:

- Dirty Read
- Non-repeatable Read
- Phantom Read

Each anomaly was reproduced and then prevented by applying the appropriate transaction isolation level.

## 2. Environment

| Component | Details |
|---|---|
| Database | SQL Server |
| Execution environment | Docker |
| Database name | QuotesDb |
| Test table | dbo.IsolationDemo |
| Sessions | Two independent SQL Server connections |
| Tool | VS Code SQL Server extension |
| Language | T-SQL |

## 3. Project Files

| File | Description |
|---|---|
| `setup.sql` | Creates the IsolationDemo table and inserts sample employee records. |
| `dirty-read.sql` | Reproduces a dirty read using READ UNCOMMITTED and demonstrates prevention using READ COMMITTED. |
| `non-repeatable-read.sql` | Reproduces a non-repeatable read using READ COMMITTED and demonstrates prevention using REPEATABLE READ. |
| `phantom-read.sql` | Reproduces a phantom read using REPEATABLE READ and demonstrates prevention using SERIALIZABLE. |
| `result.md` | Documents the experiments, observations, and isolation-level comparison. |

## 4. Experiment Results

### Experiment 1 — Dirty Read

**Reproduced using:** READ UNCOMMITTED  
**Prevented using:** READ COMMITTED

Session 1 updated Alice's salary from 40,000 to 60,000 without committing the transaction. Session 2 used READ UNCOMMITTED and was able to read the uncommitted value.

Session 1 then rolled back the transaction, restoring Alice's salary to 40,000.

With READ COMMITTED, Session 2 could not read the uncommitted change and had to wait until Session 1 completed its transaction.

**Observation:** A transaction can read data that another transaction has not committed when READ UNCOMMITTED is used.

### Experiment 2 — Non-repeatable Read

**Reproduced using:** READ COMMITTED  
**Prevented using:** REPEATABLE READ

Session 1 read Alice's salary. Session 2 updated the same row and committed the change. When Session 1 executed the same SELECT again, it received a different salary value.

The experiment was repeated using REPEATABLE READ. Session 1 retained its shared lock on the row, preventing Session 2 from updating it until Session 1 committed.

**Observation:** The same row can return different values within one transaction under READ COMMITTED. REPEATABLE READ prevents this by retaining shared locks.

### Experiment 3 — Phantom Read

**Reproduced using:** REPEATABLE READ  
**Prevented using:** SERIALIZABLE

Session 1 executed a range query to retrieve employees whose salary was greater than or equal to 50,000. Session 2 inserted another employee matching the same condition.

Under REPEATABLE READ, the second execution of the query returned an additional row, demonstrating a phantom read.

The experiment was repeated using SERIALIZABLE. Session 1's range locks prevented Session 2 from inserting a matching row until Session 1 committed.

**Observation:** REPEATABLE READ protects existing rows but does not prevent new matching rows from being inserted. SERIALIZABLE protects the queried range and prevents phantom reads.

## 5. Isolation Level Comparison

| Read anomaly | Reproduced using | Lowest isolation level that prevents it |
|---|---|---|
| Dirty Read | READ UNCOMMITTED | READ COMMITTED |
| Non-repeatable Read | READ COMMITTED | REPEATABLE READ |
| Phantom Read | REPEATABLE READ | SERIALIZABLE |

## 6. Key Learnings

1. **READ UNCOMMITTED:** Allows reading uncommitted changes, which can result in dirty reads.
2. **READ COMMITTED:** Prevents dirty reads by allowing transactions to read only committed data.
3. **REPEATABLE READ:** Prevents changes to rows already read within a transaction by retaining shared locks.
4. **SERIALIZABLE:** Provides the strongest isolation among these levels by protecting key ranges and preventing phantom reads.
5. Two independent database sessions are required to demonstrate concurrent transaction behaviour and observe blocking.


