using MediatR;

namespace QuotesApi.Authors.Queries;

/// <summary>
/// Read path for GET /api/authors/quotes: one page of authors with their quotes.
/// Page and Size are validated by the endpoint before this is sent.
/// </summary>
public sealed record GetAuthorQuotesQuery(
    int Page,
    int Size) : IRequest<IReadOnlyList<AuthorWithQuotes>>;
