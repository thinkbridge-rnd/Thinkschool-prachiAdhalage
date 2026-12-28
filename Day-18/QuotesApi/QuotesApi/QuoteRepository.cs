using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;
using QuotesApi.Models;

namespace QuotesApi;
public class QuoteRepository : IQuoteRepository
{
    private readonly QuotesDbContext _context;
    private readonly ILogger<QuoteRepository> _logger;



    public QuoteRepository(
        QuotesDbContext context,
        ILogger<QuoteRepository> logger)
    {
        _context = context;
        _logger = logger;
    }

    public async Task<IReadOnlyList<Quote>> GetPageAsync(
        int page,
        int size,
        CancellationToken cancellationToken)
    {
        var quotes = await _context.Quotes
            .AsNoTracking()
            .OrderBy(q => q.Id)
            .Skip((page - 1) * size)
            .Take(size)
            .ToListAsync(cancellationToken);

        _logger.LogInformation(
            "Retrieved {Count} quotes for page {Page}",
            quotes.Count, page);

        return quotes;
    }

    public async Task<Quote?> GetByIdAsync(
    int id,
    CancellationToken cancellationToken)
{
    var quote = await _context.Quotes
        .AsNoTracking()
        .FirstOrDefaultAsync(
            q => q.Id == id,
            cancellationToken);

    if (quote is null)
    {
        _logger.LogWarning(
            "Quote with ID {QuoteId} was not found", id);
    }

    return quote;
}

    public Task<Quote> AddAsync(
        Quote quote,
        CancellationToken cancellationToken) =>
        AddAsync(quote, notification: null, cancellationToken);

    public async Task<Quote> AddAsync(
        Quote quote,
        QuotesApi.Notifications.QuoteNotification? notification,
        CancellationToken cancellationToken)
    {
        _context.Quotes.Add(quote);

        // Day 18: the notification references the quote through its navigation,
        // so EF inserts the quote first, copies the new Quote.Id into QuoteId,
        // then inserts the notification. SaveChanges wraps both INSERTs in one
        // transaction; with the SQL Server retry strategy the whole SaveChanges
        // is retried as one unit.
        if (notification is not null)
            _context.QuoteNotifications.Add(notification);

        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Created quote with ID {QuoteId}; notification queued: {NotificationQueued}",
            quote.Id, notification is not null);

        return quote;
    }

    public async Task<bool> DeleteAsync(
        int id,
        CancellationToken cancellationToken)
    {
        var quote = await _context.Quotes
            .FirstOrDefaultAsync(
                q => q.Id == id,
                cancellationToken);

        if (quote is null)
            return false;

        quote.Delete();
        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Soft-deleted quote with ID {QuoteId}", id);

        return true;
    }
}