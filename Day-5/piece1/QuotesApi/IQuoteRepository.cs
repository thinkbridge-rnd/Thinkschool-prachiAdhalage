using QuotesApi.Models;

namespace QuotesApi;

public interface IQuoteRepository
{
    Task<IReadOnlyList<Quote>> GetPageAsync(
        int page,
        int size,
        CancellationToken cancellationToken);

    Task<Quote?> GetByIdAsync(
        int id,
        CancellationToken cancellationToken);

    // Loads every requested quote in a single query (WHERE Id IN (...)).
    // Missing or soft-deleted ids are simply absent from the result.
    Task<IReadOnlyList<Quote>> GetByIdsAsync(
        IReadOnlyCollection<int> ids,
        CancellationToken cancellationToken);

    Task<Quote> AddAsync(
        Quote quote,
        CancellationToken cancellationToken);

    Task<bool> DeleteAsync(
        int id,
        CancellationToken cancellationToken);
}