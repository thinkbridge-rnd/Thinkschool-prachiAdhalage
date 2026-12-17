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

    public async Task<IReadOnlyList<Quote>> GetByIdsAsync(
        IReadOnlyCollection<int> ids,
        CancellationToken cancellationToken)
    {
        if (ids.Count == 0)
            return [];

        return await _context.Quotes
            .AsNoTracking()
            .Where(q => ids.Contains(q.Id))
            .ToListAsync(cancellationToken);
    }

    public async Task<Quote> AddAsync(
        Quote quote,
        CancellationToken cancellationToken)
    {
        _context.Quotes.Add(quote);
        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Created quote with ID {QuoteId}", quote.Id);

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