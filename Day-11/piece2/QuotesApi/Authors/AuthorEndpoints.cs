using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;

namespace QuotesApi.Authors;

public sealed record AuthorQuoteItem(int Id, string Text);

public sealed record AuthorWithQuotes(string Author, int QuoteCount, IReadOnlyList<AuthorQuoteItem> Quotes);

public static class AuthorEndpoints
{
    // Day 11 fix of the deliberately slow endpoint (see ../../profiling for
    // the before/after numbers and plans). Same URL, validation and response.
    //
    // Before: 1 query for the page of authors + 1 query PER AUTHOR (N+1), each
    //         a full scan because Author was an unindexed nvarchar(max).
    // After:  ONE query. The author page is composed as a subquery (it is
    //         never materialised on its own), only the needed columns are
    //         projected, and the covering index IX_Quotes_IsDeleted_Author
    //         (IsDeleted, Author) INCLUDE (Text) turns both parts into index
    //         seeks instead of table scans.
    public static IEndpointRouteBuilder MapAuthorEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/authors/quotes", async (
            int? page,
            int? size,
            QuotesDbContext db,
            CancellationToken cancellationToken) =>
        {
            var currentPage = page ?? 1;
            var pageSize = size ?? 20;

            var errors = new Dictionary<string, string[]>();
            if (currentPage < 1)
                errors["page"] = ["Page must be at least 1."];
            if (pageSize < 1 || pageSize > 100)
                errors["size"] = ["Size must be between 1 and 100."];
            if (errors.Count > 0)
                return Results.ValidationProblem(errors);

            var skip = (currentPage - 1) * pageSize;

            // ONE round trip: the page's quotes, already in response order.
            // The author page is written inside the lambda so it becomes an
            // IN (...) subquery and skip/pageSize become SQL parameters. (Built
            // as a separate IQueryable variable, EF inlined OFFSET/FETCH as
            // constants and SQL Server cached a separate plan for every page.)
            var rows = await db.Quotes
                .AsNoTracking()
                .Where(q => db.Quotes
                    .Select(x => x.Author)
                    .Distinct()
                    .OrderBy(author => author)
                    .Skip(skip)
                    .Take(pageSize)
                    .Contains(q.Author))
                .OrderBy(q => q.Author)
                .ThenBy(q => q.Id)
                .Select(q => new { q.Author, q.Id, q.Text })
                .ToListAsync(cancellationToken);

            // Group in memory; rows are sorted by Author, so groups keep that order.
            var result = rows
                .GroupBy(row => row.Author)
                .Select(group =>
                {
                    var quotes = group
                        .Select(row => new AuthorQuoteItem(row.Id, row.Text))
                        .ToList();

                    return new AuthorWithQuotes(group.Key, quotes.Count, quotes);
                })
                .ToList();

            return Results.Ok(result);
        });

        return app;
    }
}
