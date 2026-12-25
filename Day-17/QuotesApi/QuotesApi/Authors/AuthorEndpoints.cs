using MediatR;
using QuotesApi.Authors.Queries;

namespace QuotesApi.Authors;

public static class AuthorEndpoints
{
    // GET /api/authors/quotes: a page of authors, each with all of their quotes.
    // Same URL, validation and response as Day 11. The query itself now lives
    // behind MediatR: GetAuthorQuotesHandler -> IAuthorQuotesReader, which is
    // the Dapper reader in the app (see DapperAuthorQuotesReader). The Day 11
    // EF query is kept unchanged in EfAuthorQuotesReader for comparison.
    public static IEndpointRouteBuilder MapAuthorEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/authors/quotes", async (
            int? page,
            int? size,
            ISender sender,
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

            var result = await sender.Send(
                new GetAuthorQuotesQuery(currentPage, pageSize),
                cancellationToken);

            return Results.Ok(result);
        });

        return app;
    }
}
