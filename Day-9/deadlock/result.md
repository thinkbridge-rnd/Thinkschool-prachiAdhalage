# Day 9 — Deadlock Reproduction and Resolution

## 1. Objective
Reproduce a classic two-resource deadlock using two SQL Server sessions, capture the deadlock graph, and resolve the issue using consistent lock ordering.

## 2. Files

| File | Purpose |
|---|---|
| `setup.sql` | Creates and initializes the DeadlockDemo table. |
| `session1-deadlock.sql` | Reproduces the deadlock from Session 1. |
| `session2-deadlock.sql` | Reproduces the deadlock from Session 2. |
| `capture-deadlock.sql` | Captures deadlock information using Extended Events. |
| `deadlock-graph.xml` | Stores the captured deadlock XML. |
| `deadlock-graph.png` | Visual representation of the deadlock graph. |
| `session1-fixed.sql` | Applies consistent lock ordering in Session 1. |
| `session2-fixed.sql` | Applies consistent lock ordering in Session 2. |

## 3. Deadlock Reproduction

Two sessions updated the same two accounts in opposite orders:

- Session 1: Account A → Account B
- Session 2: Account B → Account A

Each session held a lock on one account while waiting for the other. This created a circular wait.

SQL Server detected the deadlock and selected a victim, rolling back its transaction.

## 4. Deadlock Graph

The captured XML and PNG graph show the involved processes, resources, and lock dependencies.

The graph identifies the circular wait and the deadlock victim.

## 5. Resolution

Both fixed scripts update accounts in the same order:

**Account A → Account B**

Consistent lock ordering prevents the circular wait that caused the original deadlock.

Both fixed scripts executed successfully after the original transactions were cleared.

## 6. Verification

The final query against `dbo.DeadlockDemo` returned:

| Account ID | Account Name | Balance |
|---|---|---:|
| 1 | Account A | 800 |
| 2 | Account B | 1800 |

## 7. Key Learning

A deadlock occurs when transactions hold locks while waiting for resources held by one another. SQL Server detects the circular wait and chooses a transaction to roll back. Using a consistent resource-access order reduces the possibility of deadlocks.