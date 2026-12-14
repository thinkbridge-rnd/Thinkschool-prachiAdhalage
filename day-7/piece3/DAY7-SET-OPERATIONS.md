# Day 7: set operations from a spec (UNION / INTERSECT / EXCEPT)

**Task:** answer three business questions with set operators: authors with quotes but no tags; authors in both the 'classic' and 'modern' sets; the combined distinct tag list across two categories. For each, note which operator and why.

| File | What it does |
|---|---|
| [`sql/task3-setup.sql`](sql/task3-setup.sql) | Creates `Tags` and `QuoteTags`, seeds tags, quote tags and the `classic` / `modern` collections |
| [`sql/task3-set-operations.sql`](sql/task3-set-operations.sql) | The three queries, plus comparison versions |
| [`sql/task3-teardown.sql`](sql/task3-teardown.sql) | Removes everything the setup added |

## Setup: pure SQL, no EF Core changes

The schema had no tags, and the `Collections` table was empty. Instead of adding entities and migrations, `task3-setup.sql` adds the data straight to `QuotesApi/quotes.db`:

- **New tables:** `Tags (Id, Name, Category)`, unique on `(Name, Category)`, and `QuoteTags (QuoteId, TagId)`, primary key on both.
- **Existing tables:** the `classic` and `modern` collections go into `Collections` / `CollectionItem`, owned by `test@example.com`.
- **Safe to re-run:** it uses `CREATE TABLE IF NOT EXISTS`, `INSERT OR IGNORE` and `NOT EXISTS`. A second run adds nothing.
- **Matched by Author + Text, not Id.** The script ends with a check that lists any seed row that didn't match a quote; it returned no rows.
- **The app is unaffected.** EF Core's startup migration only applies its own migrations and ignores unknown tables. After the setup, the API started normally and `GET /api/quotes` returned 200.

After setup: **12 tags, 33 quote tags, 2 collections, 17 collection items.** Quotes are unchanged (51, 3 of them deleted).

| Category | Tags |
|---|---|
| theme | wisdom, change, life, learning, happiness, action |
| virtue | **wisdom**, courage, discipline, patience |
| tone | hopeful, reflective (the category Q3 must leave out) |

The data also contains two traps on purpose:
- **Prachi's only tagged quote is deleted.** Q1 must still list Prachi.
- **A deleted Prachi quote is still in `classic`**, because soft delete doesn't remove collection items, and an active one is in `modern`. Q2 must not list Prachi.

## From question to set

The key step is to restate each question as sets before writing SQL:

| Business question | As sets | Operator |
|---|---|---|
| Authors with quotes but no tags | {authors with an active quote} **−** {authors with a tagged active quote} | `EXCEPT` |
| Authors in both 'classic' and 'modern' | {authors in classic} **∩** {authors in modern} | `INTERSECT` |
| Combined distinct tags across two categories | {theme tags} **∪** {virtue tags}, without duplicates | `UNION` |

## Q1. Authors with quotes but no tags: `EXCEPT`

```sql
SELECT Author
FROM Quotes
WHERE IsDeleted = 0

EXCEPT

SELECT q.Author
FROM Quotes AS q
JOIN QuoteTags AS qt ON qt.QuoteId = q.Id
WHERE q.IsDeleted = 0

ORDER BY Author;
```

| Author |
|---|
| Epictetus |
| Prachi |
| Socrates |
| Steve Jobs |

**Why `EXCEPT`:** "has quotes **but not** tags" is a set difference: everything in the first list that isn't in the second. `EXCEPT` also removes duplicates, so an author with five untagged quotes appears once without `DISTINCT`.

- "No tags" is read at the **author** level. Seneca has some untagged quotes, but also tagged ones, so Seneca is correctly left out.
- If the second branch drops `IsDeleted = 0`, **Prachi disappears** (comparison C1: 3 rows), because Prachi's only tagged quote is deleted.
- The `NOT EXISTS` version (C2) gives the same 4 authors but needs `DISTINCT`. Avoid `NOT IN (subquery)`: if the subquery ever returns a NULL, it returns no rows at all.

## Q2. Authors in both 'classic' and 'modern': `INTERSECT`

```sql
SELECT q.Author
FROM Collections AS c
JOIN CollectionItem AS ci ON ci.CollectionId = c.Id
JOIN Quotes AS q ON q.Id = ci.QuoteId
WHERE c.Name = 'classic'
  AND q.IsDeleted = 0

INTERSECT

SELECT q.Author
FROM Collections AS c
JOIN CollectionItem AS ci ON ci.CollectionId = c.Id
JOIN Quotes AS q ON q.Id = ci.QuoteId
WHERE c.Name = 'modern'
  AND q.IsDeleted = 0

ORDER BY Author;
```

| Author |
|---|
| Rumi |
| Seneca |

**Why `INTERSECT`:** "in **both** sets" is an intersection, and the query reads like the question: one branch per set.

- Without `IsDeleted = 0`, **Prachi appears** (C3: 3 rows). The deleted quote still sits in `classic`.
- `GROUP BY Author HAVING COUNT(DISTINCT c.Name) = 2` (C4) gives the same answer, but you have to work out why it's correct, and it's easy to get wrong (for example, `COUNT(*)` instead of `COUNT(DISTINCT ...)`).

## Q3. Combined distinct tag list across two categories: `UNION`

```sql
SELECT Name
FROM Tags
WHERE Category = 'theme'

UNION

SELECT Name
FROM Tags
WHERE Category = 'virtue'

ORDER BY Name;
```

| Name |
|---|
| action |
| change |
| courage |
| discipline |
| happiness |
| learning |
| life |
| patience |
| wisdom |

9 tags: 6 theme + 4 virtue, with `wisdom` in both, counted once. The `tone` tags are correctly left out.

**Why `UNION`:** "combined" is a union and "distinct" means removing duplicates, which `UNION` does. **`UNION ALL` (C5) returns 10 rows with `wisdom` twice**, wrong for "distinct".

- `SELECT DISTINCT Name ... WHERE Category IN ('theme', 'virtue')` (C6) gives the same 9 rows, because both lists come from one table. `UNION` is the right choice when the two lists come from **different** queries or tables, for example tags used in the `classic` collection combined with tags used in `modern`.

## Rules to remember

1. **Set operators compare whole rows.** Select only the column the question asks about. Adding `Id` makes every row unique and the operator does nothing.
2. **Each branch needs the same number of columns, with compatible types.** The result's column names come from the first `SELECT`.
3. **Only one `ORDER BY`, at the very end.** It sorts the combined result.
4. **`UNION`, `INTERSECT` and `EXCEPT` remove duplicates; `UNION ALL` doesn't.** Use `UNION ALL` only when duplicates are meaningful, or when you know there are none (it's faster).
5. **Filter deleted rows in every branch.** Raw SQL bypasses EF Core's soft-delete filter.
6. **Set operators treat NULLs as equal; `=` and `NOT IN` don't.**
7. **Precedence differs.** SQL Server evaluates `INTERSECT` before `UNION` and `EXCEPT`, while SQLite goes left to right. When mixing operators, use parentheses or CTEs.
8. **Case sensitivity differs.** SQLite compares text case-sensitively by default; the default SQL Server collation doesn't. `'Seneca'` and `'seneca'` are two authors in SQLite and one in SQL Server.

## Running it

The `sqlite3` command-line tool, DB Browser for SQLite, or a VS Code SQLite extension all work.

```bash
cd Day-7/piece3
sqlite3 QuotesApi/quotes.db < sql/task3-setup.sql
sqlite3 QuotesApi/quotes.db < sql/task3-set-operations.sql
# to undo:
sqlite3 QuotesApi/quotes.db < sql/task3-teardown.sql
```

Stop the API before running the setup or teardown, so the database isn't locked.
