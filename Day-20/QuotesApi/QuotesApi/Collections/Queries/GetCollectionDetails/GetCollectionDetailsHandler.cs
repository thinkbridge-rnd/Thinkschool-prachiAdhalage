using MediatR;
using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;

namespace QuotesApi.Collections.Queries;

/// <summary>
/// Read path. Skips the repository and the Collection aggregate on purpose:
/// nothing is validated or changed, so the query goes straight to the
/// DbContext, without tracking, and selects only the columns the screen needs.
/// </summary>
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
