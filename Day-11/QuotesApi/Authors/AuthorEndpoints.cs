using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;

namespace QuotesApi.Authors;

public sealed record AuthorQuoteItem(int Id, string Text);

public sealed record AuthorWithQuotes(string Author, int QuoteCount, IReadOnlyList<AuthorQuoteItem> Quotes);

public static class AuthorEndpoints
{
    // Day 11: DELIBERATELY SLOW endpoint, kept slow on purpose for profiling.
    // Do not copy this pattern. Two problems are built in:
    //   1. N+1 queries: one query for the page of authors, then one more query
    //      PER AUTHOR for that author's quotes (1 + size round trips).
    //   2. Missing index: Quotes.Author is nvarchar(max) with no index, so the
    //      DISTINCT author query and every per-author WHERE Author = @p query
    //      scan the whole Quotes table (50,000 rows).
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

            // Query 1: a page of distinct authors (full scan + sort, no index).
            var authors = await db.Quotes
                .AsNoTracking()
                .Select(q => q.Author)
                .Distinct()
                .OrderBy(author => author)
                .Skip((currentPage - 1) * pageSize)
                .Take(pageSize)
                .ToListAsync(cancellationToken);

            var result = new List<AuthorWithQuotes>(authors.Count);

            // Queries 2..N+1: one round trip per author (the N+1).
            foreach (var author in authors)
            {
                var quotes = await db.Quotes
                    .AsNoTracking()
                    .Where(q => q.Author == author)
                    .OrderBy(q => q.Id)
                    .Select(q => new AuthorQuoteItem(q.Id, q.Text))
                    .ToListAsync(cancellationToken);

                result.Add(new AuthorWithQuotes(author, quotes.Count, quotes));
            }

            return Results.Ok(result);
        });

        return app;
    }
}
