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

    Task<Quote> AddAsync(
        Quote quote,
        CancellationToken cancellationToken);

    // Day 18: saves the quote and its outbox row in one SaveChanges, i.e. one
    // database transaction: both are stored, or neither.
    Task<Quote> AddAsync(
        Quote quote,
        QuotesApi.Notifications.QuoteNotification? notification,
        CancellationToken cancellationToken);

    Task<bool> DeleteAsync(
        int id,
        CancellationToken cancellationToken);
}