-- LEFT JOIN + IS NULL ("anti-join"): quotes that are in no collection.
-- Every quote is kept; ci.* is NULL when there is no matching collection item.
-- Note: the condition on q goes in WHERE, the match condition stays in ON.
SELECT q.Id, q.Author, q.Text
FROM Quotes AS q
LEFT JOIN CollectionItem AS ci
       ON ci.QuoteId = q.Id
WHERE q.IsDeleted = 0
  AND ci.Id IS NULL
ORDER BY q.Id
LIMIT 5;
