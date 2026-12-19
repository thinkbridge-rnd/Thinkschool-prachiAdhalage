# Day 12: Read models + CQRS-lite

Reads and writes have different shapes. The **Collections** feature is now split into:

- a **write model**: the `Collection` aggregate (normalized, validated). Each change is a MediatR **command**, and its handler goes through `ICollectionRepository`.
- a **read model**: `CollectionDetailsReadModel` (denormalized, shaped for the collection screen). It comes from a MediatR **query**, and its handler projects straight from the `DbContext`.

There is no event sourcing, no extra table and **no migration**. The read model is a LINQ projection over the same tables.

---

## Why Collections

| | Write side | Read side (collection screen) |
|---|---|---|
| Shape | `Collection` + `CollectionItem(QuoteId, AddedAt)`. An item stores **only the quote id**. | Name, item count, and **each quote's author and text** with the time it was added |
| Loads | The whole aggregate, **tracked** (`Include(Items)`), built through its constructor and backing field | Only the needed columns, **no tracking**, **one SQL query** with a join to `Quotes` |
| Rules | Name 3–80 characters, owner > 0, at most 50 items, no duplicate quote, quote must exist | None. It only displays data. |

Before Day 12, `GET /api/collections/{id}` loaded the tracked aggregate and returned only `quoteId`s. A screen then needed **1 + N calls** (`/api/quotes/{id}` for each item) to show author and text.

---

## 1. The command handler

`QuotesApi/Collections/Commands/AddQuoteToCollection/AddQuoteToCollectionCommand.cs`
```csharp
public sealed record AddQuoteToCollectionCommand(
    int CollectionId,
    int QuoteId) : IRequest<CommandResult>;
```

`QuotesApi/Collections/Commands/AddQuoteToCollection/AddQuoteToCollectionHandler.cs`
```csharp
public sealed class AddQuoteToCollectionHandler
    : IRequestHandler<AddQuoteToCollectionCommand, CommandResult>
{
    private readonly ICollectionRepository _collections;
    private readonly IQuoteRepository _quotes;
    private readonly IClock _clock;

    public AddQuoteToCollectionHandler(
        ICollectionRepository collections,
        IQuoteRepository quotes,
        IClock clock)
    {
        _collections = collections;
        _quotes = quotes;
        _clock = clock;
    }

    public async Task<CommandResult> Handle(
        AddQuoteToCollectionCommand command,
        CancellationToken cancellationToken)
    {
        // Load the whole aggregate (tracked): the rules below need every item.
        var collection = await _collections.GetByIdAsync(
            command.CollectionId, cancellationToken);

        if (collection is null)
            return CollectionErrors.CollectionNotFound(command.CollectionId);

        // Soft-deleted quotes are hidden by the query filter, so they count as missing.
        var quote = await _quotes.GetByIdAsync(
            command.QuoteId, cancellationToken);

        if (quote is null)
            return CollectionErrors.QuoteNotFound(command.QuoteId);

        try
        {
            // All mutation goes through the aggregate root:
            // max 50 items, no duplicates, positive quote id.
            collection.AddItem(command.QuoteId, _clock.UtcNow);
        }
        catch (CollectionDomainException ex)
        {
            return CommandResult.Invalid(
                CollectionErrors.RuleViolatedTitle, ex.Message);
        }

        await _collections.UpdateAsync(collection, cancellationToken);

        return CommandResult.Ok();
    }
}
```

The endpoint is now only HTTP-to-MediatR translation:
```csharp
app.MapPost("/api/collections/{id:int}/items", async (
    int id, AddQuoteRequest request, ISender sender, CancellationToken cancellationToken) =>
{
    var result = await sender.Send(
        new AddQuoteToCollectionCommand(id, request.QuoteId), cancellationToken);

    return ToNoContent(result);   // Ok -> 204, NotFound -> 404, Invalid -> 400
}).RequireAuthorization(EditCollectionsPolicy);
```

The other commands follow the same pattern: `CreateCollectionCommand`, `RemoveQuoteFromCollectionCommand` and `DeleteCollectionCommand`.

---

## 2. The query and the read model

`QuotesApi/Collections/Queries/GetCollectionDetails/GetCollectionDetailsQuery.cs`
```csharp
public sealed record GetCollectionDetailsQuery(
    int CollectionId) : IRequest<CollectionDetailsReadModel?>;
```

`QuotesApi/Collections/Queries/GetCollectionDetails/CollectionDetailsReadModel.cs`
```csharp
// Denormalized: each item already carries the quote's author and text, which the
// write model never stores. Not an EF entity: no DbSet, no table, no migration.
public sealed record CollectionDetailsReadModel(
    int Id,
    string Name,
    int OwnerId,
    int ItemCount,
    IReadOnlyList<CollectionQuoteReadModel> Items);

public sealed record CollectionQuoteReadModel(
    int QuoteId,
    string Author,
    string Text,
    DateTimeOffset AddedAt);
```

`QuotesApi/Collections/Queries/GetCollectionDetails/GetCollectionDetailsHandler.cs`
```csharp
public sealed class GetCollectionDetailsHandler
    : IRequestHandler<GetCollectionDetailsQuery, CollectionDetailsReadModel?>
{
    private readonly QuotesDbContext _db;

    public GetCollectionDetailsHandler(QuotesDbContext db)
    {
        _db = db;
    }

    public async Task<CollectionDetailsReadModel?> Handle(
        GetCollectionDetailsQuery query,
        CancellationToken cancellationToken)
    {
        // One SQL query: the collection row plus its items joined to Quotes.
        // The Quote query filter (!IsDeleted) applies inside the join, so a
        // soft-deleted quote simply drops out of the screen.
        var row = await _db.Collections
            .AsNoTracking()
            .Where(c => c.Id == query.CollectionId)
            .Select(c => new
            {
                c.Id,
                c.Name,
                c.OwnerId,
                Items = (
                    from item in c.Items
                    join quote in _db.Quotes on item.QuoteId equals quote.Id
                    select new CollectionQuoteReadModel(
                        quote.Id,
                        quote.Author,
                        quote.Text,
                        item.AddedAt))
                    .ToList()
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (row is null)
            return null;

        // Newest first. Sorted in memory (at most 50 items) because the SQLite
        // provider cannot translate ORDER BY on a DateTimeOffset column.
        var items = row.Items
            .OrderByDescending(item => item.AddedAt)
            .ThenBy(item => item.QuoteId)
            .ToList();

        return new CollectionDetailsReadModel(
            row.Id,
            row.Name,
            row.OwnerId,
            items.Count,
            items);
    }
}
```

The SQL that EF Core sent to SQL Server for this query is a **single round trip** that reads only the columns the screen needs:
```sql
SELECT [c1].[Id], [c1].[Name], [c1].[OwnerId], [s].[Id], [s].[Author], [s].[Text], [s].[AddedAt], [s].[Id0]
FROM (
    SELECT TOP(2) [c].[Id], [c].[Name], [c].[OwnerId]
    FROM [Collections] AS [c]
    WHERE [c].[Id] = @query_CollectionId
) AS [c1]
LEFT JOIN (
    SELECT [q0].[Id], [q0].[Author], [q0].[Text], [c0].[AddedAt], [c0].[Id] AS [Id0], [c0].[CollectionId]
    FROM [CollectionItem] AS [c0]
    INNER JOIN (
        SELECT [q].[Id], [q].[Author], [q].[Text]
        FROM [Quotes] AS [q]
        WHERE [q].[IsDeleted] = CAST(0 AS bit)
    ) AS [q0] ON [c0].[QuoteId] = [q0].[Id]
) AS [s] ON [c1].[Id] = [s].[CollectionId]
```

---

## 3. What got simpler

**Reads no longer build and track the Collection aggregate: one `AsNoTracking` projection gives the screen every quote's author and text in a single query instead of 1 + N calls, so the aggregate only has to guard the write rules.**

---

## Evidence: curl against SQL Server (`QuotesDb_Day11_Fix`)

Captured in Windows PowerShell 5.1 with `curl.exe`. The API was started with `dotnet run --launch-profile http` and `Database__Provider=SqlServer`. Quotes `300002`–`300004` are existing rows seeded on Day 11. Quote `300001` was already soft-deleted.

```powershell
$base  = "http://localhost:5130"
$login = Invoke-RestMethod -Method Post -Uri "$base/api/auth/login" -ContentType "application/json" -Body '{"email":"test@example.com","password":"TestPassword123!"}'
$token = $login.access_token
```

### 1. Create a collection (command, then query): `201 Created`
The command returns only the new id. The 201 body comes from the read side.
```powershell
curl.exe -i -X POST "$base/api/collections" -H "Authorization: Bearer $token" -H "Content-Type: application/json" -d '{\"name\":\"Favourites\",\"ownerId\":1}'
```
```
HTTP/1.1 201 Created
Content-Type: application/json; charset=utf-8
Location: /api/collections/2

{"id":2,"name":"Favourites","ownerId":1,"itemCount":0,"items":[]}
```

### 2. Add two quotes (command): `204 No Content`
```powershell
$id = 2
curl.exe -i -X POST "$base/api/collections/$id/items" -H "Authorization: Bearer $token" -H "Content-Type: application/json" -d '{\"quoteId\":300002}'
curl.exe -i -X POST "$base/api/collections/$id/items" -H "Authorization: Bearer $token" -H "Content-Type: application/json" -d '{\"quoteId\":300003}'
```
```
HTTP/1.1 204 No Content
HTTP/1.1 204 No Content
```

### 3. Read the collection (query, read model): `200 OK`
The items arrive denormalized (author and text) and newest first. The write model only stored `QuoteId`.
```powershell
curl.exe -i "$base/api/collections/$id"
```
```
HTTP/1.1 200 OK
Content-Type: application/json; charset=utf-8

{"id":2,"name":"Favourites","ownerId":1,"itemCount":2,"items":[
  {"quoteId":300003,"author":"Anika Achebe","text":"A quiet mind is the beginning of wisdom. #3","addedAt":"2026-12-19T06:29:02.8935473+00:00"},
  {"quoteId":300002,"author":"Ada Achebe","text":"Patience is the beginning of wisdom. #0","addedAt":"2026-12-19T06:28:28.5667033+00:00"}]}
```

### 4. Duplicate quote (aggregate rule): `400`
```powershell
curl.exe -i -X POST "$base/api/collections/$id/items" -H "Authorization: Bearer $token" -H "Content-Type: application/json" -d '{\"quoteId\":300002}'
```
```
HTTP/1.1 400 Bad Request
Content-Type: application/problem+json

{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.1","title":"Collection rule violated.","status":400,"detail":"This quote already exists in the collection.","traceId":"00-af88bf65d2389017285acbfdbb9b7de2-8eaac75b15fac8c6-03"}
```

### 5. Name too short (aggregate rule): `400`
```powershell
curl.exe -i -X POST "$base/api/collections" -H "Authorization: Bearer $token" -H "Content-Type: application/json" -d '{\"name\":\"ab\",\"ownerId\":1}'
```
```
HTTP/1.1 400 Bad Request
Content-Type: application/problem+json

{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.1","title":"Collection rule violated.","status":400,"detail":"Collection name must be between 3 and 80 characters.","traceId":"00-cb45b07837457d120e98389ad840b783-ba797dd02f2b34d4-03"}
```

### 6. Soft-deleted quote: `404`
```powershell
curl.exe -i -X POST "$base/api/collections/$id/items" -H "Authorization: Bearer $token" -H "Content-Type: application/json" -d '{\"quoteId\":300001}'
```
```
HTTP/1.1 404 Not Found
Content-Type: application/problem+json

{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.5","title":"Quote not found.","status":404,"detail":"Quote 300001 does not exist.","traceId":"00-5e19d0d4fec7eb2bc378756c72d1404e-18a7fbf623358cf7-03"}
```

### 7. Unknown collection: `404`
```powershell
curl.exe -i -X POST "$base/api/collections/999999/items" -H "Authorization: Bearer $token" -H "Content-Type: application/json" -d '{\"quoteId\":300002}'
```
```
HTTP/1.1 404 Not Found
Content-Type: application/problem+json

{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.5","title":"Collection not found.","status":404,"detail":"Collection 999999 does not exist.","traceId":"00-3a13bd91b4ecbf9ae4b09f8926a81782-3a098ba8ae8dfe3a-03"}
```

### 8. No token: `401`
```powershell
curl.exe -i -X POST "$base/api/collections" -H "Content-Type: application/json" -d '{\"name\":\"No token\",\"ownerId\":1}'
```
```
HTTP/1.1 401 Unauthorized
WWW-Authenticate: Bearer
```
> PowerShell 5.1 split the body at the space in `"No token"`, so curl also printed `curl: (3) unmatched close brace/bracket` for the leftover fragment. The request itself was sent and was rejected with 401 before the body was read.

### 9. A soft-deleted quote drops out of the read model
Add `300004` (3 items), soft-delete the quote, then read again. The `CollectionItem` row is still there, but the read query's join to `Quotes` (with its `!IsDeleted` filter) leaves it out.
```powershell
curl.exe -i -X POST "$base/api/collections/$id/items" -H "Authorization: Bearer $token" -H "Content-Type: application/json" -d '{\"quoteId\":300004}'
curl.exe -s "$base/api/collections/$id"
curl.exe -i -X DELETE "$base/api/quotes/300004" -H "Authorization: Bearer $token"
curl.exe -s "$base/api/collections/$id"
```
```
HTTP/1.1 204 No Content

{"id":2,"name":"Favourites","ownerId":1,"itemCount":3,"items":[{"quoteId":300004,"author":"Arjun Achebe","text":"Kindness becomes the beginning of wisdom. #4","addedAt":"2026-12-19T06:34:33.2821873+00:00"},{"quoteId":300003,"author":"Anika Achebe","text":"A quiet mind is the beginning of wisdom. #3","addedAt":"2026-12-19T06:29:02.8935473+00:00"},{"quoteId":300002,"author":"Ada Achebe","text":"Patience is the beginning of wisdom. #0","addedAt":"2026-12-19T06:28:28.5667033+00:00"}]}

HTTP/1.1 204 No Content

{"id":2,"name":"Favourites","ownerId":1,"itemCount":2,"items":[{"quoteId":300003,"author":"Anika Achebe","text":"A quiet mind is the beginning of wisdom. #3","addedAt":"2026-12-19T06:29:02.8935473+00:00"},{"quoteId":300002,"author":"Ada Achebe","text":"Patience is the beginning of wisdom. #0","addedAt":"2026-12-19T06:28:28.5667033+00:00"}]}
```

### 10. Remove an item (command), then remove it again
```powershell
curl.exe -i -X DELETE "$base/api/collections/$id/items/300002" -H "Authorization: Bearer $token"
curl.exe -s "$base/api/collections/$id"
curl.exe -i -X DELETE "$base/api/collections/$id/items/300002" -H "Authorization: Bearer $token"
```
```
HTTP/1.1 204 No Content

{"id":2,"name":"Favourites","ownerId":1,"itemCount":1,"items":[{"quoteId":300003,"author":"Anika Achebe","text":"A quiet mind is the beginning of wisdom. #3","addedAt":"2026-12-19T06:29:02.8935473+00:00"}]}

HTTP/1.1 404 Not Found
Content-Type: application/problem+json

{"type":"https://tools.ietf.org/html/rfc9110#section-15.5.5","title":"Quote not in collection.","status":404,"detail":"Quote 300002 does not exist in this collection.","traceId":"00-fb90677b60610fd327c1e4f14b82839b-4813ab8a5944d338-03"}
```

---

## Tests

| Suite | Result |
|---|---|
| Unit (`Quotes.Tests.Unit`) | **140 / 140 passed**, 15 of them new |
| Integration (`QuotesApi.Tests`, SQL Server via Testcontainers) | **125 / 126 passed** |

New tests:
- `Quotes.Tests.Unit/Collections/CollectionCommandHandlerTests.cs`: 13 tests. They exercise every command handler with NSubstitute repositories and a `FakeClock`, with no database and no HTTP: Ok, NotFound, Invalid (duplicate, full collection, bad name), and that nothing is saved on failure.
- `Quotes.Tests.Unit/Collections/GetCollectionDetailsHandlerSqliteTests.cs`: 2 tests. They run the read handler on in-memory SQLite (the default provider) and check newest-first order, the soft-deleted quote being left out, and the unknown id returning null.
- `QuotesApi.Tests/CollectionReadModelTests.cs`: 5 tests. Through the HTTP API on SQL Server: author, text and order; soft-deleted quote left out; empty collection; 404 ProblemDetails; and a create, add item, GET round trip.

Changed test: `CollectionCancellationTests` now cancels a **DELETE** (a command) instead of GET. GET goes through the read side and no longer touches `ICollectionRepository`, so the blocking repository is now only reached by commands.

The one failure, `QuoteExtensionsTests.TestHostStartup_AppliesEfCoreMigrations`, was **inherited from Day 11** (the file is identical). Day 11 added a third SQL Server migration (`AddQuoteAuthorIndex`), but this test still expects exactly 2. It is unrelated to the CQRS change.

---

## Files

**New**
```
QuotesApi/common/CommandResult.cs                         Ok / NotFound / Invalid (+ Title, Detail)
QuotesApi/Collections/Commands/
├── CollectionErrors.cs                                   shared ProblemDetails titles and messages
├── CreateCollection/CreateCollectionCommand.cs + CreateCollectionHandler.cs
├── AddQuoteToCollection/AddQuoteToCollectionCommand.cs + AddQuoteToCollectionHandler.cs
├── RemoveQuoteFromCollection/RemoveQuoteFromCollectionCommand.cs + RemoveQuoteFromCollectionHandler.cs
└── DeleteCollection/DeleteCollectionCommand.cs + DeleteCollectionHandler.cs
QuotesApi/Collections/Queries/GetCollectionDetails/
├── GetCollectionDetailsQuery.cs
├── CollectionDetailsReadModel.cs
└── GetCollectionDetailsHandler.cs
Quotes.Tests.Unit/Collections/CollectionCommandHandlerTests.cs
Quotes.Tests.Unit/Collections/GetCollectionDetailsHandlerSqliteTests.cs
QuotesApi.Tests/CollectionReadModelTests.cs
```

**Changed**
- `QuotesApi/QuotesApi.csproj`: adds `MediatR 12.5.0`.
- `QuotesApi/QuoteExtensions.cs`: `services.AddMediatR(cfg => cfg.RegisterServicesFromAssemblyContaining<Program>())`.
- `QuotesApi/Collections/CollectionExtensions.cs`: the endpoints only call `ISender.Send(...)` and map `CommandResult` to 201/204/400/404. GET returns the read model. Routes and authorization policies are unchanged.
- `QuotesApi.Tests/CollectionCancellationTests.cs`: see Tests above.

**Deleted**
- `QuotesApi/Collections/CollectionResponse.cs`: replaced by `CollectionDetailsReadModel` for both GET and the POST 201 body.

**Unchanged:** `Collection`, `CollectionItem`, the repositories, `QuotesDbContext`, `Program.cs`, and all migrations.

---

## Notes
- **MediatR 12.5.0** is the last Apache-2.0 version. Version 13 and later need a license key.
- **No migration.** The read model is a query-time projection (records with no `DbSet`), and the write handlers reuse the existing aggregate and repository. The schema is unchanged.
- **Consistency.** The read model is built from the same tables at query time, so it is always up to date. There is no projection table to keep in sync.
- **Running against SQL Server.** The connection string contains a password, so it is supplied through environment variables, never `appsettings.json`:
  ```powershell
  $env:Database__Provider = "SqlServer"
  $env:ConnectionStrings__QuotesDbSqlServer = "Server=localhost,1433;Database=QuotesDb_Day11_Fix;User Id=sa;Password=<sa password>;TrustServerCertificate=True"
  dotnet run --launch-profile http
  ```
