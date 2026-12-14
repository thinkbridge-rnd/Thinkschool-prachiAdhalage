-- Day 7 task 3 teardown: removes everything task3-setup.sql added.
-- Dialect: SQLite (day-7/piece3/QuotesApi/quotes.db).
-- Quotes and users are untouched.

BEGIN;

DROP TABLE IF EXISTS QuoteTags;
DROP TABLE IF EXISTS Tags;

-- Items first: SQLite only cascades when foreign keys are switched on.
DELETE FROM CollectionItem
WHERE CollectionId IN (
    SELECT c.Id
    FROM Collections AS c
    JOIN Users AS u ON u.Id = c.OwnerId
    WHERE u.Email = 'test@example.com' AND c.Name IN ('classic', 'modern')
);

DELETE FROM Collections
WHERE Name IN ('classic', 'modern')
  AND OwnerId IN (SELECT Id FROM Users WHERE Email = 'test@example.com');

COMMIT;
