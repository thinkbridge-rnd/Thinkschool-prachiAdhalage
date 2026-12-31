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

    // Day 19: saves the quote and its outbox event in one database
    // transaction: both are stored, or neither. createEvent runs after the
    // quote's INSERT, so the event can carry the new Quote.Id.
    Task<Quote> AddAsync(
        Quote quote,
        Func<Quote, QuotesApi.Messaging.OutboxMessage>? createEvent,
        CancellationToken cancellationToken);

    Task<bool> DeleteAsync(
        int id,
        CancellationToken cancellationToken);
}