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
        AddAsync(quote, createEvent: null, cancellationToken);

    public async Task<Quote> AddAsync(
        Quote quote,
        Func<Quote, QuotesApi.Messaging.OutboxMessage>? createEvent,
        CancellationToken cancellationToken)
    {
        if (createEvent is null)
        {
            _context.Quotes.Add(quote);
            await _context.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Created quote with ID {QuoteId}; event queued: {EventQueued}", quote.Id, false);
            return quote;
        }

        // Day 19: the event's payload needs the quote's database id, so this
        // takes two INSERTs (quote, then outbox row) inside ONE explicit
        // transaction: both are committed, or neither.
        // The SQL Server retry strategy does not allow a transaction we open
        // ourselves unless the whole unit runs inside the strategy, so it does
        // (same pattern as RefreshTokenService). Before a retry the change
        // tracker is cleared and a fresh copy of the quote is added, because
        // the failed attempt (rolled back) had already given the first copy an
        // id. With SQLite the default strategy just runs it once.
        var strategy = _context.Database.CreateExecutionStrategy();
        var attempt = 0;

        var (saved, outboxMessage) = await strategy.ExecuteAsync(async () =>
        {
            var toSave = quote;
            if (attempt++ > 0)
            {
                _context.ChangeTracker.Clear();
                toSave = quote.CopyForRetry();
            }

            await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);

            _context.Quotes.Add(toSave);
            await _context.SaveChangesAsync(cancellationToken);   // INSERT quote: Id is now known

            // Day 20: the event carries QuoteId (FK to Quotes), so EF links it
            // to toSave.OutboxMessages; the database refuses an event for a
            // quote that does not exist. A failure here rolls the quote back too.
            var message = createEvent(toSave);
            _context.OutboxMessages.Add(message);
            await _context.SaveChangesAsync(cancellationToken);   // INSERT outbox row

            await transaction.CommitAsync(cancellationToken);
            return (toSave, message);
        });

        _logger.LogInformation(
            "Created quote with ID {QuoteId}; event queued: {EventQueued} ({EventType} {MessageId})",
            saved.Id, true, outboxMessage.Type, outboxMessage.Id);

        return saved;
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