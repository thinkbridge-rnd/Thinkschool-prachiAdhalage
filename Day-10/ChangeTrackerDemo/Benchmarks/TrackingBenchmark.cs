
using BenchmarkDotNet.Attributes;
using ChangeTrackerDemo.Data;
using Microsoft.EntityFrameworkCore;

namespace ChangeTrackerDemo.Benchmarks;

[MemoryDiagnoser]
public class TrackingBenchmark
{
    private DbContextOptions<QuotesDbContext> _options = null!;

    [GlobalSetup]
    public void Setup()
    {
        var databasePath =
            Environment.GetEnvironmentVariable("QUOTES_DB_PATH");

        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new InvalidOperationException(
                "Database path was not configured.");
        }

        _options = new DbContextOptionsBuilder<QuotesDbContext>()
            .UseSqlite($"Data Source={databasePath}")
            .Options;
    }

    [Benchmark(Baseline = true)]
    public async Task TrackingQuery()
    {
        using var context = new QuotesDbContext(_options);

        var quotes = await context.Quotes
            .OrderBy(q => q.Id)
            .Take(10_000)
            .ToListAsync();

        if (quotes.Count != 10_000)
            throw new InvalidOperationException("Expected 10,000 quotes.");
    }

    [Benchmark]
    public async Task NoTrackingQuery()
    {
        using var context = new QuotesDbContext(_options);

        var quotes = await context.Quotes
            .AsNoTracking()
            .OrderBy(q => q.Id)
            .Take(10_000)
            .ToListAsync();

        if (quotes.Count != 10_000)
            throw new InvalidOperationException("Expected 10,000 quotes.");
    }
}
