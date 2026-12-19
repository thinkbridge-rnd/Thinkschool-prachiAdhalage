using MediatR;

namespace QuotesApi.Authors.Queries;

/// <summary>
/// Uses whichever IAuthorQuotesReader is registered. In the app that is the
/// Dapper reader (the hot read path); the EF reader stays for comparison.
/// </summary>
public sealed class GetAuthorQuotesHandler
    : IRequestHandler<GetAuthorQuotesQuery, IReadOnlyList<AuthorWithQuotes>>
{
    private readonly IAuthorQuotesReader _reader;

    public GetAuthorQuotesHandler(IAuthorQuotesReader reader)
    {
        _reader = reader;
    }

    public Task<IReadOnlyList<AuthorWithQuotes>> Handle(
        GetAuthorQuotesQuery query,
        CancellationToken cancellationToken) =>
        _reader.GetPageAsync(query.Page, query.Size, cancellationToken);
}
