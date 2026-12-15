# Day 8 — Covering Indexes + Included Columns

## 1. Objective

Eliminate the Key Lookup performed by a basic non-clustered index by adding the required non-key columns with the `INCLUDE` clause.

**Database:** SQL Server (Docker)  
**Table:** `dbo.Quotes`  
**Dataset:** 100,000 sample records  
**Test query:** Retrieve `Id`, `Author`, `Text`, and `CreatedAt` for `Author = N'Author 42'`.

## 2. Baseline: Before the non-clustered index

The query was executed before creating the Author index:

```sql
SET STATISTICS IO ON;

SELECT Id, Author, Text, CreatedAt
FROM dbo.Quotes
WHERE Author = N'Author 42';

SET STATISTICS IO OFF;
GO
```

**Logical reads: 1,254**

This is the table-scan baseline recorded in the first indexing experiment.

## 3. Basic non-clustered index — Before INCLUDE

```sql
CREATE NONCLUSTERED INDEX IX_Quotes_Author
ON dbo.Quotes (Author);
GO
```

The same query was executed again:

```sql
SET STATISTICS IO ON;

SELECT Id, Author, Text, CreatedAt
FROM dbo.Quotes
WHERE Author = N'Author 42';

SET STATISTICS IO OFF;
GO
```

**Logical reads: 319**

### Execution plan: Before INCLUDE

![Before INCLUDE execution plan](screenshots/before-include.png)

The plan shows:

- **Index Seek** on `IX_Quotes_Author` to find matching Author values.
- **Key Lookup** on the clustered index `IX_Quotes_Id` to retrieve the remaining requested columns.
- **Nested Loops** to combine the seek and lookup operations.

The Key Lookup is needed because `Text` and `CreatedAt` are not stored in the basic non-clustered index.

## 4. Covering non-clustered index — After INCLUDE

The basic Author index was dropped and recreated with `Text` and `CreatedAt` as included columns:

```sql
DROP INDEX IX_Quotes_Author
ON dbo.Quotes;
GO

CREATE NONCLUSTERED INDEX IX_Quotes_Author
ON dbo.Quotes (Author)
INCLUDE (Text, CreatedAt);
GO
```

The exact same SELECT query was executed again:

```sql
SET STATISTICS IO ON;

SELECT Id, Author, Text, CreatedAt
FROM dbo.Quotes
WHERE Author = N'Author 42';

SET STATISTICS IO OFF;
GO
```

**Logical reads: 5**

### Execution plan: After INCLUDE

![After INCLUDE execution plan](screenshots/after-include.png)

The plan shows an **Index Seek** on `IX_Quotes_Author` without a Key Lookup.

The index contains all columns needed by the query:

- `Author` is the index key.
- `Text` and `CreatedAt` are included columns.
- `Id` is available through the clustered index key.

SQL Server can therefore satisfy this query directly from the non-clustered index.

## 5. Before-and-after comparison

| Stage          | Index configuration                | Logical reads |
| -------------- | ---------------------------------- | ------------: |
| Baseline       | No Author non-clustered index      |         1,254 |
| Before INCLUDE | `Author`                           |           319 |
| After INCLUDE  | `Author INCLUDE (Text, CreatedAt)` |             5 |

### Calculation 1: Basic non-clustered index improvement

Logical reads reduced:

`1,254 - 319 = 935`

Percentage reduction:

`((1,254 - 319) / 1,254) × 100 = 74.56%`

### Calculation 2: Improvement from adding INCLUDE columns

Logical reads reduced:

`319 - 5 = 314`

Percentage reduction:

`((319 - 5) / 319) × 100 = 98.43%`

## 6. Observations

1. Without an Author index, the query performed a table scan and recorded 1,254 logical reads.
2. The basic non-clustered index reduced logical reads to 319, but the plan still required a Key Lookup to retrieve columns missing from the index.
3. Adding `Text` and `CreatedAt` with `INCLUDE` made the index a covering index for this SELECT query.
4. The after-INCLUDE plan showed an Index Seek without a Key Lookup, and logical reads decreased to 5.
5. The same SELECT query was used for the before- and after-INCLUDE comparison; the index definition was the change being tested.

## 7. Conclusion

This experiment demonstrates how included columns can turn a basic non-clustered index into a covering index. The basic index on `Author` required a Key Lookup to retrieve `Text` and `CreatedAt`. After adding those columns with the `INCLUDE` clause, SQL Server could retrieve all requested columns directly from the non-clustered index.

Logical reads decreased from **319 to 5** after adding included columns, a reduction of approximately **98.43%**. Compared with the original baseline of 1,254 logical reads, the covering-index query used approximately **99.60% fewer logical reads**.

**Key learning:** Use index key columns to support searching and filtering, and consider `INCLUDE` columns when a query frequently needs additional columns returned by the SELECT list. Included columns can eliminate Key Lookups, but they also increase index storage and maintenance costs.

## 8. Evidence files

Save the execution-plan screenshots in the `screenshots` subfolder:

- `screenshots/before-include.png`
- `screenshots/after-include.png`

The SQL used for this experiment is available in `included-columns.sql`.
