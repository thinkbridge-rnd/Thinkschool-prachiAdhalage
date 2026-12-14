# Day 7 — Joins and CTEs at depth

**Task:** in one statement, return each author with their quote count and their most-recent quote, using a CTE (not a correlated subquery in the SELECT).

**Database:** the Quotes API's own SQLite database, `QuotesApi/quotes.db`.

- **Schema:** the `AddQuoteCreatedAt` migration added a UTC `Quotes.CreatedAt` column.
- **Data:** 30 quotes from 12 authors, created through `POST /api/quotes` so `CreatedAt` comes from the API's clock. Two were then soft-deleted through `DELETE /api/quotes/{id}`: Seneca's newest (id 30) and Prachi's newest (id 29). The query must skip both.

## The SQL

File: [`sql/task1-author-summary.sql`](sql/task1-author-summary.sql)

```sql
WITH ActiveQuotes AS (
    -- Raw SQL bypasses EF Core's soft-delete query filter, so filter here once.
    SELECT Id, Author, Text, CreatedAt
    FROM Quotes
    WHERE IsDeleted = 0
),
AuthorCounts AS (
    SELECT Author, COUNT(*) AS QuoteCount
    FROM ActiveQuotes
    GROUP BY Author
),
RankedQuotes AS (
    -- rn = 1 is each author's newest quote; Id breaks a tie on equal timestamps.
    SELECT Author,
           Text,
           CreatedAt,
           ROW_NUMBER() OVER (
               PARTITION BY Author
               ORDER BY CreatedAt DESC, Id DESC
           ) AS rn
    FROM ActiveQuotes
)
SELECT c.Author,
       c.QuoteCount,
       r.Text      AS MostRecentQuote,
       r.CreatedAt AS MostRecentAtUtc
FROM AuthorCounts AS c
INNER JOIN RankedQuotes AS r
        ON r.Author = c.Author
       AND r.rn = 1
ORDER BY c.QuoteCount DESC, c.Author
LIMIT 10;
```

For SQL Server or Azure SQL, keep the same CTEs and use `SELECT TOP (10) ...` instead of `LIMIT 10`.

## Result set (top 10 rows)

| Author          | QuoteCount | MostRecentQuote                                                               | MostRecentAtUtc             |
| --------------- | ---------- | ----------------------------------------------------------------------------- | --------------------------- |
| Marcus Aurelius | 4          | Very little is needed to make a happy life.                                   | 2026-12-14 05:20:44.5882505 |
| Rumi            | 4          | The wound is the place where the Light enters you.                            | 2026-12-14 05:20:46.8323698 |
| Seneca          | 4          | Difficulties strengthen the mind, as labor does the body.                     | 2026-12-14 05:20:36.7627963 |
| Confucius       | 3          | Our greatest glory is not in never falling, but in rising every time we fall. | 2026-12-14 05:20:42.3553261 |
| Maya Angelou    | 3          | Try to be a rainbow in someone's cloud.                                       | 2026-12-14 05:20:43.4774485 |
| Albert Einstein | 2          | Imagination is more important than knowledge.                                 | 2026-12-14 05:20:41.2445273 |
| Lao Tzu         | 2          | Nature does not hurry, yet everything is accomplished.                        | 2026-12-14 05:20:39.0064323 |
| Oscar Wilde     | 2          | Experience is simply the name we give our mistakes.                           | 2026-12-14 05:20:40.1245405 |
| Epictetus       | 1          | First say to yourself what you would be; then do what you have to do.         | 2026-12-14 05:20:37.884342  |
| Mark Twain      | 1          | The secret of getting ahead is getting started.                               | 2026-12-14 05:20:34.5208274 |

Seneca shows **4**, not 5. Their most recent quote is id 19, because the newer id 30 is soft-deleted. Prachi (1 active quote) and Steve Jobs (1) are ranks 11 and 12, so they fall outside the top 10.

## Why a CTE instead of a correlated subquery

**The CTE reads `Quotes` once and ranks every author's quotes in a single pass with `ROW_NUMBER()`. A correlated subquery in the SELECT runs again for every author row (twice here, once for the text and once for the date), and each run scans `Quotes` again. The CTE also splits the logic into named steps you can read and test one at a time.**

## Points to remember

- **Soft delete:** EF Core hides deleted quotes automatically, but **raw SQL doesn't**. Without `WHERE IsDeleted = 0`, Seneca would show 5 quotes and the deleted id 30 as most recent.
- **Ties in the ranking:** `ORDER BY CreatedAt DESC, Id DESC` means two quotes with the same timestamp still give exactly one `rn = 1`.
- **Ties in the output:** three authors have 4 quotes, so `ORDER BY QuoteCount DESC, c.Author` makes the top 10 come out in the same order every time.
- **UTC:** `CreatedAt` is stored in UTC (10:50 IST = 05:20 UTC). Convert only when displaying.

## Join and CTE practice (same database)

Folder: [`sql/practice/`](sql/practice/)

| File                                        | Shows                                                                                                                                                          | Result                                      |
| ------------------------------------------- | -------------------------------------------------------------------------------------------------------------------------------------------------------------- | ------------------------------------------- |
| `1-inner-join-users-quotes.sql`             | **INNER JOIN** Users and Quotes. `OwnerId` is TEXT but `Users.Id` is INTEGER, so the join converts `CAST(u.Id AS TEXT)` (Entra users' OwnerIds aren't numbers) | `test@example.com` has 28 active quotes     |
| `2-left-join-quotes-not-in-collections.sql` | **LEFT JOIN + `IS NULL`** (anti-join): quotes that are in no collection                                                                                        | All quotes; no collections exist yet        |
| `3-recursive-cte-cross-join-calendar.sql`   | A **recursive CTE** generates the last 7 days, a **CROSS JOIN** pairs authors with days, and a **LEFT JOIN** fills in counts with 0 for empty days             | Seneca: 4 today, 0 on the 6 days before     |
| `4-non-recursive-cte-share-of-total.sql`    | A **non-recursive CTE** reused twice, plus a **CROSS JOIN** with a one-row total                                                                               | Marcus Aurelius, Rumi, Seneca at 14.3% each |
