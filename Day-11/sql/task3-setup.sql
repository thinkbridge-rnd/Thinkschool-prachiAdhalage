-- Day 7 task 3 setup: tags and the 'classic' / 'modern' collections, in pure SQL.
-- Dialect: SQLite (day-7/piece3/QuotesApi/quotes.db).
--
-- EF Core does not know about Tags / QuoteTags: no entity, no migration.
-- The app's startup migration only applies its own migrations, so it leaves
-- these tables alone. Undo everything with task3-teardown.sql.
--
-- Safe to run again: tables use IF NOT EXISTS, inserts skip rows already there.
-- Quotes are matched by Author + Text (not Id), so it works on any copy of the
-- database that has the same quotes. The last statement lists seed rows that
-- did not match a quote; it must return no rows.

BEGIN;

-- ---------------------------------------------------------------------------
-- Schema
-- ---------------------------------------------------------------------------

CREATE TABLE IF NOT EXISTS Tags (
    Id       INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT,
    Name     TEXT    NOT NULL,
    Category TEXT    NOT NULL,
    -- The same name may exist in two categories ('wisdom' as theme and virtue).
    UNIQUE (Name, Category)
);

CREATE TABLE IF NOT EXISTS QuoteTags (
    QuoteId INTEGER NOT NULL REFERENCES Quotes (Id) ON DELETE CASCADE,
    TagId   INTEGER NOT NULL REFERENCES Tags (Id)   ON DELETE CASCADE,
    PRIMARY KEY (QuoteId, TagId)
);

CREATE INDEX IF NOT EXISTS IX_QuoteTags_TagId ON QuoteTags (TagId);

-- ---------------------------------------------------------------------------
-- Tags: three categories. 'wisdom' is in both theme and virtue, so UNION and
-- UNION ALL give different answers. 'tone' is the category Q3 must leave out.
-- ---------------------------------------------------------------------------

INSERT OR IGNORE INTO Tags (Name, Category) VALUES
    ('wisdom',     'theme'),
    ('change',     'theme'),
    ('life',       'theme'),
    ('learning',   'theme'),
    ('happiness',  'theme'),
    ('action',     'theme'),
    ('wisdom',     'virtue'),
    ('courage',    'virtue'),
    ('discipline', 'virtue'),
    ('patience',   'virtue'),
    ('hopeful',    'tone'),
    ('reflective', 'tone');

-- ---------------------------------------------------------------------------
-- Quote tags. Left completely untagged on purpose: Epictetus, Socrates,
-- Steve Jobs, Prachi (Q1's answer). Prachi's DELETED quote is tagged: a query
-- that forgets IsDeleted = 0 would wrongly drop Prachi from Q1.
-- Seneca has tagged and untagged quotes: Seneca has tags, so is not in Q1.
-- ---------------------------------------------------------------------------

CREATE TEMP TABLE SeedQuoteTags (Author TEXT, Text TEXT, TagName TEXT, Category TEXT);

INSERT INTO SeedQuoteTags VALUES
    ('Albert Einstein',   'Life is like riding a bicycle. To keep your balance you must keep moving.', 'life', 'theme'),
    ('Albert Einstein',   'Life is like riding a bicycle. To keep your balance you must keep moving.', 'action', 'theme'),
    ('Albert Einstein',   'Imagination is more important than knowledge.', 'learning', 'theme'),
    ('Aristotle',         'Well begun is half done.', 'action', 'theme'),
    ('Aristotle',         'Quality is not an act, it is a habit.', 'discipline', 'virtue'),
    ('Aristotle',         'The roots of education are bitter, but the fruit is sweet.', 'learning', 'theme'),
    ('Aristotle',         'The roots of education are bitter, but the fruit is sweet.', 'patience', 'virtue'),
    ('Benjamin Franklin', 'An investment in knowledge pays the best interest.', 'learning', 'theme'),
    ('Benjamin Franklin', 'An investment in knowledge pays the best interest.', 'wisdom', 'virtue'),
    ('Benjamin Franklin', 'Lost time is never found again.', 'discipline', 'virtue'),
    ('Confucius',         'It does not matter how slowly you go as long as you do not stop.', 'patience', 'virtue'),
    ('Confucius',         'Real knowledge is to know the extent of one''s ignorance.', 'wisdom', 'theme'),
    ('Confucius',         'Our greatest glory is not in never falling, but in rising every time we fall.', 'courage', 'virtue'),
    ('Lao Tzu',           'A journey of a thousand miles begins with a single step.', 'action', 'theme'),
    ('Lao Tzu',           'Nature does not hurry, yet everything is accomplished.', 'patience', 'virtue'),
    ('Marcus Aurelius',   'You have power over your mind, not outside events.', 'discipline', 'virtue'),
    ('Marcus Aurelius',   'Very little is needed to make a happy life.', 'happiness', 'theme'),
    ('Marcus Aurelius',   'The happiness of your life depends upon the quality of your thoughts.', 'happiness', 'theme'),
    ('Marcus Aurelius',   'Loss is nothing else but change, and change is Nature''s delight.', 'change', 'theme'),
    ('Mark Twain',        'The secret of getting ahead is getting started.', 'action', 'theme'),
    ('Maya Angelou',      'Nothing will work unless you do.', 'action', 'theme'),
    ('Maya Angelou',      'We may encounter many defeats but we must not be defeated.', 'courage', 'virtue'),
    ('Maya Angelou',      'Try to be a rainbow in someone''s cloud.', 'hopeful', 'tone'),
    ('Oscar Wilde',       'Experience is simply the name we give our mistakes.', 'learning', 'theme'),
    ('Rumi',              'What you seek is seeking you.', 'life', 'theme'),
    ('Rumi',              'Yesterday I was clever, so I wanted to change the world. Today I am wise, so I am changing myself.', 'change', 'theme'),
    ('Rumi',              'Yesterday I was clever, so I wanted to change the world. Today I am wise, so I am changing myself.', 'wisdom', 'theme'),
    ('Rumi',              'The wound is the place where the Light enters you.', 'hopeful', 'tone'),
    ('Seneca',            'While we wait for life, life passes.', 'life', 'theme'),
    ('Seneca',            'Difficulties strengthen the mind, as labor does the body.', 'courage', 'virtue'),
    ('Seneca',            'True happiness is to enjoy the present, without anxious dependence upon the future.', 'happiness', 'theme'),
    ('Seneca',            'If a man knows not to which port he sails, no wind is favorable.', 'reflective', 'tone'),
    ('Prachi',            'Ship small, ship often.', 'action', 'theme');

INSERT OR IGNORE INTO QuoteTags (QuoteId, TagId)
SELECT q.Id, t.Id
FROM SeedQuoteTags AS s
JOIN Quotes AS q ON q.Author = s.Author AND q.Text = s.Text
JOIN Tags   AS t ON t.Name = s.TagName AND t.Category = s.Category;

-- ---------------------------------------------------------------------------
-- Collections, owned by test@example.com. Seneca and Rumi are in both (Q2's
-- answer). Prachi's quote in 'classic' was soft-deleted after being added
-- (soft delete does not remove collection items), and Prachi's active quote
-- is in 'modern': a query that forgets IsDeleted = 0 would add Prachi to Q2.
-- AddedAt uses the format EF Core writes for DateTimeOffset, so the API can
-- read these collections too.
-- ---------------------------------------------------------------------------

-- Collections.Name has no unique constraint, so NOT EXISTS prevents duplicates.
INSERT INTO Collections (Name, OwnerId)
SELECT n.Name, u.Id
FROM (SELECT 'classic' AS Name UNION ALL SELECT 'modern') AS n
JOIN Users AS u ON u.Email = 'test@example.com'
WHERE NOT EXISTS (
    SELECT 1 FROM Collections AS c WHERE c.Name = n.Name AND c.OwnerId = u.Id
);

CREATE TEMP TABLE SeedCollectionItems (CollectionName TEXT, Author TEXT, Text TEXT);

INSERT INTO SeedCollectionItems VALUES
    ('classic', 'Seneca',          'While we wait for life, life passes.'),
    ('classic', 'Seneca',          'Difficulties strengthen the mind, as labor does the body.'),
    ('classic', 'Marcus Aurelius', 'You have power over your mind, not outside events.'),
    ('classic', 'Marcus Aurelius', 'The happiness of your life depends upon the quality of your thoughts.'),
    ('classic', 'Aristotle',       'Well begun is half done.'),
    ('classic', 'Confucius',       'It does not matter how slowly you go as long as you do not stop.'),
    ('classic', 'Lao Tzu',         'A journey of a thousand miles begins with a single step.'),
    ('classic', 'Epictetus',       'First say to yourself what you would be; then do what you have to do.'),
    ('classic', 'Rumi',            'What you seek is seeking you.'),
    ('classic', 'Prachi',          'Ship small, ship often.'),
    ('modern',  'Maya Angelou',    'Nothing will work unless you do.'),
    ('modern',  'Mark Twain',      'The secret of getting ahead is getting started.'),
    ('modern',  'Albert Einstein', 'Life is like riding a bicycle. To keep your balance you must keep moving.'),
    ('modern',  'Steve Jobs',      'Stay hungry, stay foolish.'),
    ('modern',  'Seneca',          'Luck is what happens when preparation meets opportunity.'),
    ('modern',  'Rumi',            'Yesterday I was clever, so I wanted to change the world. Today I am wise, so I am changing myself.'),
    ('modern',  'Prachi',          'Learning by building.');

-- The unique index on (CollectionId, QuoteId) makes OR IGNORE skip duplicates.
INSERT OR IGNORE INTO CollectionItem (CollectionId, QuoteId, AddedAt)
SELECT c.Id, q.Id, '2026-12-14 06:00:00+00:00'
FROM SeedCollectionItems AS s
JOIN Users       AS u ON u.Email = 'test@example.com'
JOIN Collections AS c ON c.Name = s.CollectionName AND c.OwnerId = u.Id
JOIN Quotes      AS q ON q.Author = s.Author AND q.Text = s.Text;

-- ---------------------------------------------------------------------------
-- Check: every seed row must have matched. Expect no rows.
-- ---------------------------------------------------------------------------

SELECT 'quote tag' AS Kind, s.Author, s.Text
FROM SeedQuoteTags AS s
WHERE NOT EXISTS (SELECT 1 FROM Quotes q WHERE q.Author = s.Author AND q.Text = s.Text)
   OR NOT EXISTS (SELECT 1 FROM Tags t WHERE t.Name = s.TagName AND t.Category = s.Category)
UNION ALL
SELECT 'collection item', s.Author, s.Text
FROM SeedCollectionItems AS s
WHERE NOT EXISTS (SELECT 1 FROM Quotes q WHERE q.Author = s.Author AND q.Text = s.Text)
   OR NOT EXISTS (SELECT 1 FROM Users u WHERE u.Email = 'test@example.com');

DROP TABLE SeedQuoteTags;
DROP TABLE SeedCollectionItems;

COMMIT;



















-- ===========================================================================
-- Comparisons (for the write-up; not part of the answer)
-- ===========================================================================

-- C1. Q1 without IsDeleted = 0 in the second branch: Prachi disappears, because
--     Prachi's only tagged quote is a deleted one. Wrong answer.
SELECT Author FROM Quotes WHERE IsDeleted = 0
EXCEPT
SELECT q.Author FROM Quotes AS q JOIN QuoteTags AS qt ON qt.QuoteId = q.Id
ORDER BY Author;

-- C2. Q1 with NOT EXISTS instead of EXCEPT: same 4 authors. Needs DISTINCT,
--     because NOT EXISTS keeps one row per quote, while EXCEPT removes duplicates.
SELECT DISTINCT a.Author
FROM Quotes AS a
WHERE a.IsDeleted = 0
  AND NOT EXISTS (
      SELECT 1
      FROM Quotes AS q
      JOIN QuoteTags AS qt ON qt.QuoteId = q.Id
      WHERE q.Author = a.Author
        AND q.IsDeleted = 0
  )
ORDER BY a.Author;

-- C3. Q2 without IsDeleted = 0: Prachi appears (deleted quote still sits in
--     'classic'). Wrong answer.
SELECT q.Author
FROM Collections AS c
JOIN CollectionItem AS ci ON ci.CollectionId = c.Id
JOIN Quotes AS q ON q.Id = ci.QuoteId
WHERE c.Name = 'classic'
INTERSECT
SELECT q.Author
FROM Collections AS c
JOIN CollectionItem AS ci ON ci.CollectionId = c.Id
JOIN Quotes AS q ON q.Id = ci.QuoteId
WHERE c.Name = 'modern'
ORDER BY Author;

-- C4. Q2 with GROUP BY / HAVING instead of INTERSECT: same answer, harder to read.
SELECT q.Author
FROM Collections AS c
JOIN CollectionItem AS ci ON ci.CollectionId = c.Id
JOIN Quotes AS q ON q.Id = ci.QuoteId
WHERE c.Name IN ('classic', 'modern')
  AND q.IsDeleted = 0
GROUP BY q.Author
HAVING COUNT(DISTINCT c.Name) = 2
ORDER BY q.Author;

-- C5. Q3 with UNION ALL: 'wisdom' appears twice. Wrong for "distinct".
SELECT Name FROM Tags WHERE Category = 'theme'
UNION ALL
SELECT Name FROM Tags WHERE Category = 'virtue'
ORDER BY Name;

-- C6. Q3 without a set operator: same answer here, because both lists come from
--     one table. UNION earns its place when the two lists come from different
--     queries or tables.
SELECT DISTINCT Name
FROM Tags
WHERE Category IN ('theme', 'virtue')
ORDER BY Name;


-- ===========================================================================
-- SQL Server / Azure SQL notes
-- ===========================================================================
-- * EXCEPT, INTERSECT and UNION work as written above.
-- * Precedence: SQL Server evaluates INTERSECT before UNION and EXCEPT; SQLite
--   goes left to right. When mixing operators, use parentheses or CTEs.
-- * Text comparison: the default SQL Server collation ignores case, so
--   'Seneca' and 'seneca' would be one author there and two in SQLite.
