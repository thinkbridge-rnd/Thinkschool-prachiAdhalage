using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;

namespace QuotesApi.Authors;

/// <summary>
/// EF Core version: the Day 11 fixed query, moved here unchanged from
/// AuthorEndpoints so it can be compared with the Dapper version.
///
/// Day 11 history:
///   Before: 1 query for the page of authors + 1 query PER AUTHOR (N+1), each
///           a full scan because Author was an unindexed nvarchar(max).
///   After:  ONE query. The author page is composed as a subquery (it is
///           never materialised on its own), only the needed columns are
///           projected, and the covering index IX_Quotes_IsDeleted_Author
///           (IsDeleted, Author) INCLUDE (Text) turns both parts into index
///           seeks instead of table scans.
/// </summary>
public sealed class EfAuthorQuotesReader : IAuthorQuotesReader
{
    private readonly QuotesDbContext _db;

    public EfAuthorQuotesReader(QuotesDbContext db)
    {
        _db = db;
    }

    public async Task<IReadOnlyList<AuthorWithQuotes>> GetPageAsync(
        int page,
        int size,
        CancellationToken cancellationToken)
    {
        var skip = (page - 1) * size;
        var db = _db;

        // ONE round trip: the page's quotes, already in response order.
        // The author page is written inside the lambda so it becomes an
        // IN (...) subquery and skip/size become SQL parameters. (Built
        // as a separate IQueryable variable, EF inlined OFFSET/FETCH as
        // constants and SQL Server cached a separate plan for every page.)
        // The query filter adds IsDeleted = 0 to both parts automatically.
        var rows = await db.Quotes
            .AsNoTracking()
            .Where(q => db.Quotes
                .Select(x => x.Author)
                .Distinct()
                .OrderBy(author => author)
                .Skip(skip)
                .Take(size)
                .Contains(q.Author))
            .OrderBy(q => q.Author)
            .ThenBy(q => q.Id)
            .Select(q => new AuthorQuoteRow { Author = q.Author, Id = q.Id, Text = q.Text })
            .ToListAsync(cancellationToken);

        return AuthorQuotesGrouping.Group(rows);
    }
}
