namespace QuotesApi.Authors;

/// <summary>
/// Reads one page of authors, each with all of their (non-deleted) quotes.
/// Two implementations return identical results:
///   EfAuthorQuotesReader     - EF Core LINQ (the Day 11 baseline)
///   DapperAuthorQuotesReader - hand-written SQL through Dapper (Day 12 hot path)
/// </summary>
public interface IAuthorQuotesReader
{
    Task<IReadOnlyList<AuthorWithQuotes>> GetPageAsync(
        int page,
        int size,
        CancellationToken cancellationToken);
}
