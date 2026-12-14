-- INNER JOIN: only rows that match on both sides.
-- Quotes.OwnerId is TEXT, Users.Id is INTEGER: convert the INTEGER side to TEXT.
-- (Converting OwnerId to a number instead would fail for Entra users,
--  whose OwnerId is not a number, and would stop an index on OwnerId being used.)
SELECT u.Email,
       COUNT(q.Id) AS ActiveQuotes
FROM Users AS u
INNER JOIN Quotes AS q
        ON q.OwnerId = CAST(u.Id AS TEXT)
       AND q.IsDeleted = 0
GROUP BY u.Email;
