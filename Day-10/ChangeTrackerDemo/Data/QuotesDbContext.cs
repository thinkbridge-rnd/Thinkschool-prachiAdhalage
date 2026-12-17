
using Microsoft.EntityFrameworkCore;
using ChangeTrackerDemo.Models;

namespace ChangeTrackerDemo.Data;

public class QuotesDbContext : DbContext
{
    public QuotesDbContext(DbContextOptions<QuotesDbContext> options)
        : base(options)
    {
    }

    public DbSet<Quote> Quotes => Set<Quote>();
}
