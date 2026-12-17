
using Microsoft.EntityFrameworkCore;
using QueryTranslationDemo.Models;

namespace QueryTranslationDemo.Data;

public class QuotesDbContext : DbContext
{
    public QuotesDbContext(
        DbContextOptions<QuotesDbContext> options)
        : base(options)
    {
    }

    public DbSet<Quote> Quotes => Set<Quote>();
}
