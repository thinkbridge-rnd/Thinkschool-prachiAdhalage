# Day 10 – EF Core Query Translation and Projections

## 1. Objective

Understand how Entity Framework Core translates LINQ queries into SQL, inspect the generated SQL statements, optimize data retrieval using projections, and identify and fix inefficient client-side filtering.

## 2. Environment and Setup

- Framework: .NET 10
- ORM: Entity Framework Core 10
- Database: SQLite
- Dataset: 10,000 sample quote records
- SQL logging: Enabled using `LogTo()`

The database was created using `EnsureCreated()` and populated with 10,000 sample records.

## 3. Query Translation and SQL Logging

Configured EF Core SQL logging to inspect the actual SQL statements generated from LINQ queries.

```csharp
.LogTo(Console.WriteLine, LogLevel.Information)
```

This helped verify how C# LINQ expressions are translated into SQL and executed by SQLite.

## 4. Original Query vs Projection

### Original Query – Fetching Complete Entities

```csharp
var quotes = await context.Quotes
    .OrderBy(q => q.Id)
    .Take(5)
    .ToListAsync();
```

Generated SQL:

```sql
SELECT "q"."Id", "q"."Author", "q"."Text"
FROM "Quotes" AS "q"
ORDER BY "q"."Id"
LIMIT @p;
```

This query retrieves all three columns: Id, Author, and Text.

### Projected Query – Fetching Required Columns

```csharp
var quotes = await context.Quotes
    .OrderBy(q => q.Id)
    .Take(5)
    .Select(q => new QuoteDto
    {
        Author = q.Author,
        Text = q.Text
    })
    .ToListAsync();
```

Generated SQL:

```sql
SELECT "q"."Author", "q"."Text"
FROM "Quotes" AS "q"
ORDER BY "q"."Id"
LIMIT @p;
```

This query retrieves only Author and Text, avoiding the unnecessary Id column.

### Comparison

| Metric | Original Query | Projected Query |
|---|---:|---:|
| Records retrieved | 5 | 5 |
| Columns retrieved | 3 | 2 |
| Logged execution time | 5 ms | 0 ms |

**Observation:** Projection reduces the amount of data retrieved by selecting only the required columns. The execution times are individual SQL logging observations, not benchmark measurements.



## 5. Client-Side vs Server-Side Evaluation

To understand the performance implications of client-side filtering, implemented two separate approaches.

### A. Client-Side Filtering

```csharp
var quotes = context.Quotes
    .AsEnumerable()
    .Where(q => q.Author.StartsWith("Author 1")
                && q.Author.Length > 8)
    .ToList();
```

Generated SQL:

```sql
SELECT "q"."Id", "q"."Author", "q"."Text"
FROM "Quotes" AS "q";
```

The database returned all 10,000 records. The filtering operation was then performed in the C# application.

### B. Server-Side Filtering

```csharp
var quotes = await context.Quotes
    .Where(q => q.Author.StartsWith("Author 1")
                && q.Author.Length > 8)
    .Select(q => new QuoteDto
    {
        Author = q.Author,
        Text = q.Text
    })
    .ToListAsync();
```

Generated SQL:

```sql
SELECT "q"."Author", "q"."Text"
FROM "Quotes" AS "q"
WHERE "q"."Author" LIKE 'Author 1%'
  AND length("q"."Author") > 8;
```

The database performed the filtering and returned only the matching records and required columns.

### Comparison

| Metric | Client-Side | Server-Side |
|---|---:|---:|
| Total database records | 10,000 | 10,000 |
| Records transferred | 10,000 | 1,111 |
| Columns transferred | 3 | 2 |
| Final matching records | 1,111 | 1,111 |
| Filtering location | C# application | SQLite database |

**Observation:** Both approaches returned the same 1,111 matching records. However, server-side filtering avoided transferring unnecessary records and columns, making it more efficient for this workload.

## 6. What Could Break

Unsupported LINQ operations or custom C# methods can cause query translation failures. Using `AsEnumerable()` too early can result in unnecessary data retrieval and increased memory usage. Incorrect projections may also omit fields required by the application.

## 7. Conclusion

This assignment demonstrated how EF Core translates LINQ queries into SQL and how SQL logging helps inspect database operations. Through projection and client-side versus server-side filtering experiments, I understood how to retrieve only the required data and improve query efficiency by performing supported filtering operations directly in the database.