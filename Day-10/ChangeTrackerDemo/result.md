# Day 10 — EF Core Change Tracker and AsNoTracking

## 1. Objective

The objective of this experiment was to understand EF Core change tracking, identity resolution, and the performance benefits of `AsNoTracking()` for read-heavy operations.

## 2. Implementation

Created an independent .NET 10 console application using EF Core 10 and SQLite.

- Created a `Quote` entity and `QuotesDbContext`.
- Created a SQLite database named `quotes.db`.
- Seeded 10,000 sample quote records.
- Implemented normal tracking and no-tracking queries.
- Demonstrated identity resolution using three query modes.
- Used BenchmarkDotNet with MemoryDiagnoser to measure execution time and memory allocations.

## 3. Query Variants

**Tracking query**

```csharp
var quotes = await context.Quotes
    .OrderBy(q => q.Id)
    .Take(10_000)
    .ToListAsync();
```

**No-tracking query**

```csharp
var quotes = await context.Quotes
    .AsNoTracking()
    .OrderBy(q => q.Id)
    .Take(10_000)
    .ToListAsync();
```

Both queries retrieve the same 10,000 records. The difference is that the first tracks the entities while the second does not.

## 4. Identity Resolution Results

Tested the same database entity twice within a single query and compared the resulting object references using `ReferenceEquals()`.

| Query type | Result |
|---|---|
| Tracking | True |
| AsNoTracking | False |
| AsNoTrackingWithIdentityResolution | True |

**Observation:** Tracking queries reuse an existing tracked entity. Normal no-tracking queries create separate instances, while no-tracking with identity resolution reuses the same instance through a temporary tracker.

## 5. Performance Benchmark

BenchmarkDotNet v0.14.0 was used with MemoryDiagnoser.

Environment:
- Operating System: Windows 11
- .NET SDK: 10.0.404
- Runtime: .NET 10.0.15
- Database: SQLite
- Records: 10,000

### Actual Results

| Metric | Tracking | AsNoTracking |
|---|---:|---:|
| Mean execution time | 27.90 ms | 11.68 ms |
| Memory allocated | 9.12 MB | 3.81 MB |
| Allocation ratio | 1.00 | 0.42 |

### Analysis

- AsNoTracking reduced average execution time by approximately 58.1%.
- Memory allocation decreased by approximately 58.2%.
- The no-tracking query was approximately 2.39 times faster in this experiment.

These measurements include DbContext creation and query execution. Both variants used equivalent conditions and fresh DbContext instances.

## 6. When Not to Use AsNoTracking

AsNoTracking should generally not be used when retrieved entities need to be modified and automatically persisted through SaveChanges(), because EF Core does not track those modifications.

## 7. What I Learned

I learned how EF Core's Change Tracker maintains entity states and detects modifications. I understood identity resolution and the differences between tracking, no-tracking, and no-tracking with identity resolution. The benchmark demonstrated that AsNoTracking can significantly reduce memory allocations and execution time for read-only queries.

## 8. Conclusion

The experiment demonstrated that AsNoTracking is beneficial for read-heavy workloads where entity modifications are unnecessary. Normal tracking remains useful when entities need to be modified and saved through EF Core.
