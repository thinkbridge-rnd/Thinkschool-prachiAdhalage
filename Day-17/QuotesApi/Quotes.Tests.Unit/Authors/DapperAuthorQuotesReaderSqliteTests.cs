using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using QuotesApi.Authors;
using QuotesApi.Data;
using QuotesApi.Models;

namespace Quotes.Tests.Unit.Authors;

/// <summary>
/// Day 12: the Dapper reader on SQLite, the app's default provider. Its SQL
/// is hand-written (LIMIT/OFFSET instead of SQL Server's OFFSET/FETCH), and
/// Dapper does not apply EF's IsDeleted query filter, so both are checked
/// here, together with parity against the EF reader on the same data.
/// </summary>
public sealed class DapperAuthorQuotesReaderSqliteTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Created =
        new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

    private SqliteConnection _connection = null!;
    private DbContextOptions<QuotesDbContext> _options = null!;

    public async Task InitializeAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        _options = new DbContextOptionsBuilder<QuotesDbContext>()
            .UseSqlite(_connection)
            .Options;

        await using var db = new QuotesDbContext(_options);
        await db.Database.EnsureCreatedAsync();

        foreach (var (author, text) in new[]
        {
            ("Carol", "C1"), ("Alice", "A1"), ("Bob", "B1"), ("Alice", "A2"),
        })
        {
            db.Quotes.Add(Quote.Create(author, text, "owner", Created).Value!);
            await db.SaveChangesAsync();
        }

        var onlyDeleted = Quote.Create("Aaron", "gone", "owner", Created).Value!;
        var aliceDeleted = Quote.Create("Alice", "A-deleted", "owner", Created).Value!;
        onlyDeleted.Delete();
        aliceDeleted.Delete();
        db.Quotes.AddRange(onlyDeleted, aliceDeleted);
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync() => await _connection.DisposeAsync();

    [Fact]
    public async Task GetPageAsync_PagesAuthorsAndLeavesOutDeletedQuotes()
    {
        await using var db = new QuotesDbContext(_options);
        var reader = new DapperAuthorQuotesReader(db);

        var page1 = await reader.GetPageAsync(1, 2, CancellationToken.None);
        var page2 = await reader.GetPageAsync(2, 2, CancellationToken.None);
        var pastEnd = await reader.GetPageAsync(5, 2, CancellationToken.None);

        page1.Select(a => a.Author).Should().Equal("Alice", "Bob");
        page1[0].QuoteCount.Should().Be(2);
        page1[0].Quotes.Select(q => q.Text).Should().Equal("A1", "A2");
        page2.Select(a => a.Author).Should().Equal("Carol");
        pastEnd.Should().BeEmpty();
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 2)]
    [InlineData(1, 100)]
    public async Task GetPageAsync_MatchesEfReader(int page, int size)
    {
        await using var efDb = new QuotesDbContext(_options);
        await using var dapperDb = new QuotesDbContext(_options);

        var fromEf = await new EfAuthorQuotesReader(efDb)
            .GetPageAsync(page, size, CancellationToken.None);
        var fromDapper = await new DapperAuthorQuotesReader(dapperDb)
            .GetPageAsync(page, size, CancellationToken.None);

        fromDapper.Should().BeEquivalentTo(fromEf, options => options.WithStrictOrdering());
    }
}
