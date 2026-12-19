using BenchmarkDotNet.Attributes;
using Microsoft.EntityFrameworkCore;
using QuotesApi.Authors;
using QuotesApi.Data;

namespace Benchmarks;

/// <summary>
/// Day 12: EF Core vs Dapper for GET /api/authors/quotes, measured on the data
/// access call alone (no HTTP, no JSON), against the real Day 11 data in
/// QuotesDb_Day11_Fix (50,000 quotes, 1,000 authors, covering index).
///
/// Each operation creates a fresh DbContext, as one HTTP request would, then
/// reads one page of 20 authors (~1,000 rows). Page 1 is the cheapest page;
/// page 35 is the deep page the Day 11 report flagged (OFFSET walks further).
/// Read-only: nothing is written to the database.
/// </summary>
[MemoryDiagnoser]
public class AuthorQuotesBenchmark
{
    public const string ConnectionVariable = "QUOTES_BENCH_CONNECTION";

    private DbContextOptions<QuotesDbContext> _options = null!;

    [Params(1, 35)]
    public int Page { get; set; }

    public int Size { get; set; } = 20;

    [GlobalSetup]
    public void Setup()
    {
        var connectionString = Environment.GetEnvironmentVariable(ConnectionVariable)
            ?? throw new InvalidOperationException(
                $"Set {ConnectionVariable} to the SQL Server connection string.");

        _options = new DbContextOptionsBuilder<QuotesDbContext>()
            .UseSqlServer(connectionString)
            .Options;
    }

    [Benchmark(Baseline = true)]
    public async Task<int> EfCore()
    {
        await using var db = new QuotesDbContext(_options);
        var page = await new EfAuthorQuotesReader(db)
            .GetPageAsync(Page, Size, CancellationToken.None);
        return page.Count;
    }

    [Benchmark]
    public async Task<int> Dapper()
    {
        await using var db = new QuotesDbContext(_options);
        var page = await new DapperAuthorQuotesReader(db)
            .GetPageAsync(Page, Size, CancellationToken.None);
        return page.Count;
    }
}
