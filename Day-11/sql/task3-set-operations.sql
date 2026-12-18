-- Day 7 task 3: set operations from a spec.
-- Dialect: SQLite (day-7/piece3/QuotesApi/quotes.db), after running task3-setup.sql.
-- All three also run unchanged on SQL Server / Azure SQL (see notes at the end).
--
-- Every branch filters IsDeleted = 0: raw SQL bypasses EF Core's soft-delete filter.
-- Each branch selects only Author (or Name): set operators compare whole rows,
-- so adding Id would make every row unique and the operator would do nothing.


-- ---------------------------------------------------------------------------
-- Q1. Authors with quotes but no tags.                          -> EXCEPT
-- "Has quotes" minus "has a tagged quote": a set difference.
-- ---------------------------------------------------------------------------

SELECT Author
FROM Quotes
WHERE IsDeleted = 0

EXCEPT

SELECT q.Author
FROM Quotes AS q
JOIN QuoteTags AS qt ON qt.QuoteId = q.Id
WHERE q.IsDeleted = 0

ORDER BY Author;


-- ---------------------------------------------------------------------------
-- Q2. Authors in both the 'classic' and 'modern' sets.          -> INTERSECT
-- "In classic" and "in modern": an intersection.
-- ---------------------------------------------------------------------------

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


-- ---------------------------------------------------------------------------
-- Q3. Combined distinct tag list across the 'theme' and 'virtue' categories.
--                                                                -> UNION
-- "Combined" = union; "distinct" = UNION, not UNION ALL ('wisdom' is in both).
-- ---------------------------------------------------------------------------

SELECT Name
FROM Tags
WHERE Category = 'theme'

UNION

SELECT Name
FROM Tags
WHERE Category = 'virtue'

ORDER BY Name;


