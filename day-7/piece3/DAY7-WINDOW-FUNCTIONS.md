# Day 7: window functions (LAG, running count)

**Task:** per author, return each quote with a running count and the gap in days since their previous quote (LAG).

SQL: [`sql/task2-window-functions.sql`](sql/task2-window-functions.sql) (SQLite, with the SQL Server changes at the bottom).

## Data: seeded history

Every quote created through the API so far has today's timestamp, so every gap would be 0. Historical quotes with fixed UTC timestamps are therefore seeded from [`QuotesApi/Seed/quotes-seed.json`](QuotesApi/Seed/quotes-seed.json). The existing 30 rows are kept.

```bash
cd Day-7/piece3/QuotesApi
dotnet run -- --Seed:Enabled=true
# Quote seed from ...\Seed\quotes-seed.json: 21 added, 0 already present
```

- **Off by default** (`Seed:Enabled` is `false` in `appsettings.Development.json`). The integration tests also run as Development, so a seed that ran automatically would add rows to every test database.
- **Safe to run again:** a quote whose Author + Text is already in the database (deleted or not) is skipped. A second run logs `0 added, 21 already present`.
- **Same rules as the API:** every entry goes through `Quote.Create`, so a blank author or a text that's too long stops the seed with the entry number. `createdAt` must end in `Z` or an offset such as `+05:30`, so the stored time never depends on the machine's time zone.
- **Owner:** the quotes belong to `test@example.com` (`Seed:OwnerEmail`).

The seed file covers the cases the query has to handle:

| Case | Where |
|---|---|
| Uneven gaps over several months | Aristotle: 21, 49, 98 days |
| Two quotes on the same day, so the gap is 0 | Seneca, 2026-08-30 (09:05 and 18:20) |
| Two quotes at the same instant | Marcus Aurelius, 2026-08-01 05:00 |
| Crossing midnight UTC | Benjamin Franklin, 23:30 → 00:30 next day = 1 calendar day |
| An author with one quote, so LAG is NULL | Socrates |
| A soft-deleted quote | Seneca, 2026-10-11 (`"isDeleted": true`) |

## The query

```sql
WITH ActiveQuotes AS (
    SELECT Id, Author, Text, CreatedAt
    FROM Quotes
    WHERE IsDeleted = 0
),
Sequenced AS (
    SELECT Author, Id, Text, CreatedAt,
           COUNT(*) OVER (
               PARTITION BY Author
               ORDER BY CreatedAt, Id
               ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW
           ) AS RunningCount,
           LAG(CreatedAt) OVER (
               PARTITION BY Author
               ORDER BY CreatedAt, Id
           ) AS PreviousAt
    FROM ActiveQuotes
)
SELECT Author,
       RunningCount,
       date(CreatedAt) AS QuoteDateUtc,
       CAST(julianday(date(CreatedAt)) - julianday(date(PreviousAt)) AS INTEGER) AS GapDays,
       Text
FROM Sequenced
ORDER BY Author, RunningCount;
```

SQL Server: `CAST(CreatedAt AS date)` and `DATEDIFF(day, PreviousAt, CreatedAt)`. `DATEDIFF(day, ...)` counts midnights crossed, so it also gives calendar days.

## Sample rows

From `QuotesApi/quotes.db` after seeding: 51 rows in total, 3 of them deleted, so 48 rows come back. Text is shortened here.

| Author | RunningCount | QuoteDateUtc | GapDays | Text |
|---|---|---|---|---|
| Aristotle | 1 | 2026-06-05 | NULL | Well begun is half done. |
| Aristotle | 2 | 2026-06-26 | 21 | Hope is a waking dream. |
| Aristotle | 3 | 2026-08-14 | 49 | Quality is not an act, it is a habit. |
| Aristotle | 4 | 2026-11-20 | 98 | The roots of education are bitter… |
| Benjamin Franklin | 1 | 2026-09-15 | NULL | Well done is better than well said. |
| Benjamin Franklin | 2 | 2026-10-01 | 16 | An investment in knowledge pays the best interest. |
| Benjamin Franklin | 3 | 2026-10-02 | 1 | Lost time is never found again. |
| Marcus Aurelius | 1 | 2026-06-20 | NULL | The happiness of your life depends… |
| Marcus Aurelius | 2 | 2026-08-01 | 42 | Loss is nothing else but change… |
| Marcus Aurelius | 3 | 2026-08-01 | 0 | Accept the things to which fate binds you. |
| Marcus Aurelius | 4 | 2026-10-25 | 85 | When you arise in the morning… |
| Marcus Aurelius | 5 | 2026-12-14 | 50 | You have power over your mind, not outside events. |
| Marcus Aurelius | 6 | 2026-12-14 | 0 | The best revenge is not to be like your enemy. |
| Seneca | 1 | 2026-07-02 | NULL | Every new beginning comes from some other beginning's end. |
| Seneca | 2 | 2026-07-19 | 17 | Begin at once to live… |
| Seneca | 3 | 2026-08-30 | 42 | As is a tale, so is life… |
| Seneca | 4 | 2026-08-30 | 0 | Associate with people who are likely to improve you. |
| Seneca | 5 | 2026-11-05 | 67 | True happiness is to enjoy the present… |
| Seneca | 6 | 2026-12-14 | 39 | Luck is what happens when preparation meets opportunity. |
| Socrates | 1 | 2026-10-18 | NULL | The unexamined life is not worth living. |

Seneca's gap from 2026-08-30 to 2026-11-05 is **67**, not two shorter gaps, because the deleted quote of 2026-10-11 is filtered out before LAG runs. Seneca ends at a count of 9 (two deleted quotes are not counted).

## Points to remember

- **`ROWS`, not the default `RANGE`:** with `ORDER BY` and no frame, the frame is `RANGE ... CURRENT ROW`, which includes every row with the same `CreatedAt`. Marcus Aurelius's two 2026-08-01 05:00 quotes would then both show 3. `ROWS` gives 2 and 3.
- **A tie-breaker in `ORDER BY`:** `CreatedAt, Id` makes the order, and so LAG, the same on every run.
- **LAG is NULL for the first quote**, not 0. "No previous quote" and "previous quote the same day" are different answers.
- **Calendar days vs elapsed time:** the gap compares UTC dates, so 23:30 → 00:30 counts as 1. For elapsed days, use `julianday(CreatedAt) - julianday(PreviousAt)` without `date()` (gives 0.04 there).
- **Filter deleted rows before the window**, in the CTE. Filtering after would leave gaps measured from a deleted quote.
- **`LIMIT` is not per author:** `LIMIT 2` returns 2 rows in total. For each author's latest 2, use `ROW_NUMBER() OVER (PARTITION BY Author ORDER BY CreatedAt DESC, Id DESC)` and keep `rn <= 2`.

## The other window functions (same file)

**ROW_NUMBER vs RANK vs LEAD** (Marcus Aurelius):

| QuoteDateUtc | RowNum | RankByTime | DaysUntilNext |
|---|---|---|---|
| 2026-06-20 | 1 | 1 | 42 |
| 2026-08-01 | 2 | 2 | 0 |
| 2026-08-01 | 3 | 2 | 85 |
| 2026-10-25 | 4 | 4 | 50 |
| 2026-12-14 | 5 | 5 | 0 |
| … | … | … | … |
| 2026-12-14 | 8 | 8 | NULL |

`RANK` gives the tied quotes the same rank and skips the next one (2, 2, 4). `ROW_NUMBER` always counts 1, 2, 3. `LEAD` is LAG looking forward, so it's NULL on the latest quote.

**Running total with `SUM() OVER`** (quotes per month):

| MonthUtc | QuotesThisMonth | RunningTotal |
|---|---|---|
| 2026-06 | 3 | 3 |
| 2026-07 | 2 | 5 |
| 2026-08 | 5 | 10 |
| 2026-09 | 3 | 13 |
| 2026-10 | 4 | 17 |
| 2026-11 | 3 | 20 |
| 2026-12 | 28 | 48 |
