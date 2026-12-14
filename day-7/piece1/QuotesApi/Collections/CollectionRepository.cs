
using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;

namespace QuotesApi.Collections;

public sealed class CollectionRepository : ICollectionRepository
{
    private readonly QuotesDbContext _context;

    public CollectionRepository(QuotesDbContext context)
    {
        _context = context;
    }

    public async Task<Collection?> GetByIdAsync(
        int id,
        CancellationToken cancellationToken)
    {
        return await _context.Collections
            .Include(c => c.Items)
            .FirstOrDefaultAsync(
                c => c.Id == id,
                cancellationToken);
    }

    public async Task AddAsync(
        Collection collection,
        CancellationToken cancellationToken)
    {
        await _context.Collections.AddAsync(
            collection, cancellationToken);

        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task UpdateAsync(
        Collection collection,
        CancellationToken cancellationToken)
    {
        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task DeleteAsync(
        Collection collection,
        CancellationToken cancellationToken)
    {
        _context.Collections.Remove(collection);
        await _context.SaveChangesAsync(cancellationToken);
    }
}
