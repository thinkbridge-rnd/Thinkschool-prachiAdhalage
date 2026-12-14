using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;
using QuotesApi.Models;
using QuotesApi.Seed;

namespace Quotes.Tests.Unit.Seed;

public sealed class QuoteSeederTests : IDisposable
{
    private const string OwnerId = "1";

    private readonly SqliteConnection _connection;
    private readonly List<string> _tempFiles = [];

    public QuoteSeederTests()
    {
        // In-memory SQLite lives as long as the connection stays open.
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        using var db = CreateContext();
        db.Database.EnsureCreated();
    }

    public void Dispose()
    {
        _connection.Dispose();
        foreach (var file in _tempFiles)
            File.Delete(file);
    }

    [Fact]
    public void Parse_ShippedSeedFile_AllEntriesAreValid()
    {
        var path = Path.Combine(AppContext.BaseDirectory, QuoteSeeder.DefaultFilePath);

        var quotes = QuoteSeeder.Parse(File.ReadAllText(path), OwnerId);

        quotes.Should().NotBeEmpty();
        quotes.Should().OnlyContain(q => q.CreatedAt.HasValue
            && q.CreatedAt.Value.Kind == DateTimeKind.Utc
            && q.CreatedAt.Value < new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc));
        quotes.Select(q => (q.Author, q.Text)).Should().OnlyHaveUniqueItems();
        quotes.Should().Contain(q => q.IsDeleted, "the file demonstrates the soft-delete filter");
    }

    [Fact]
    public void Parse_OffsetTime_IsStoredAsUtc()
    {
        var json = """[{ "author": "A", "text": "T", "createdAt": "2026-09-01T10:00:00+05:30" }]""";

        var quote = QuoteSeeder.Parse(json, OwnerId).Single();

        quote.CreatedAt.Should().Be(new DateTime(2026, 9, 1, 4, 30, 0, DateTimeKind.Utc));
        quote.OwnerId.Should().Be(OwnerId);
        quote.IsDeleted.Should().BeFalse();
    }

    [Fact]
    public void Parse_IsDeletedTrue_ReturnsSoftDeletedQuote()
    {
        var json = """[{ "author": "A", "text": "T", "createdAt": "2026-09-01T10:00:00Z", "isDeleted": true }]""";

        QuoteSeeder.Parse(json, OwnerId).Single().IsDeleted.Should().BeTrue();
    }

    [Theory]
    [InlineData("2026-09-01T10:00:00")]
    [InlineData("not a date")]
    [InlineData(null)]
    public void Parse_TimeWithoutExplicitOffset_Throws(string? createdAt)
    {
        var value = createdAt is null ? "null" : $"\"{createdAt}\"";
        var json = $$"""[{ "author": "A", "text": "T", "createdAt": {{value}} }]""";

        var act = () => QuoteSeeder.Parse(json, OwnerId);

        act.Should().Throw<InvalidOperationException>().WithMessage("Seed entry 0*createdAt*");
    }

    [Fact]
    public void Parse_InvalidAuthor_ThrowsWithEntryIndexAndField()
    {
        var json = """
            [
              { "author": "A", "text": "T", "createdAt": "2026-09-01T10:00:00Z" },
              { "author": " ", "text": "T", "createdAt": "2026-09-01T10:00:00Z" }
            ]
            """;

        var act = () => QuoteSeeder.Parse(json, OwnerId);

        act.Should().Throw<InvalidOperationException>().WithMessage("Seed entry 1 (author)*");
    }

    [Fact]
    public async Task SeedAsync_FirstRun_InsertsEveryEntryWithItsTimestamp()
    {
        var path = WriteSeedFile("""
            [
              { "author": "A", "text": "one", "createdAt": "2026-07-01T08:00:00Z" },
              { "author": "A", "text": "two", "createdAt": "2026-07-04T08:00:00Z", "isDeleted": true }
            ]
            """);

        await using var db = CreateContext();
        var result = await QuoteSeeder.SeedAsync(db, path, OwnerId);

        result.Should().Be(new QuoteSeedResult(Added: 2, Skipped: 0));

        await using var check = CreateContext();
        var stored = await check.Quotes.IgnoreQueryFilters().OrderBy(q => q.Id).ToListAsync();
        stored.Select(q => q.CreatedAt).Should().Equal(
            new DateTime(2026, 7, 1, 8, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 7, 4, 8, 0, 0, DateTimeKind.Utc));
        stored.Select(q => q.IsDeleted).Should().Equal(false, true);

        // The soft-delete query filter still hides the deleted seed quote.
        (await check.Quotes.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task SeedAsync_SecondRun_AddsNothing()
    {
        var path = WriteSeedFile("""
            [
              { "author": "A", "text": "one", "createdAt": "2026-07-01T08:00:00Z" },
              { "author": "A", "text": "two", "createdAt": "2026-07-04T08:00:00Z", "isDeleted": true }
            ]
            """);

        await using (var db = CreateContext())
            await QuoteSeeder.SeedAsync(db, path, OwnerId);

        await using var again = CreateContext();
        var result = await QuoteSeeder.SeedAsync(again, path, OwnerId);

        result.Should().Be(new QuoteSeedResult(Added: 0, Skipped: 2));
        (await again.Quotes.IgnoreQueryFilters().CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task SeedAsync_KeepsExistingRowsAndSkipsMatchingOnes()
    {
        await using (var db = CreateContext())
        {
            var existing = Quote.Create("A", "already here", OwnerId, DateTimeOffset.UtcNow).Value!;
            db.Quotes.Add(existing);
            await db.SaveChangesAsync();
        }

        var path = WriteSeedFile("""
            [
              { "author": "A", "text": "already here", "createdAt": "2026-07-01T08:00:00Z" },
              { "author": "A", "text": "new", "createdAt": "2026-07-02T08:00:00Z" },
              { "author": "A", "text": "new", "createdAt": "2026-07-03T08:00:00Z" }
            ]
            """);

        await using var seed = CreateContext();
        var result = await QuoteSeeder.SeedAsync(seed, path, OwnerId);

        result.Should().Be(new QuoteSeedResult(Added: 1, Skipped: 2));
        (await seed.Quotes.CountAsync()).Should().Be(2);
    }

    private QuotesDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<QuotesDbContext>()
            .UseSqlite(_connection)
            .Options);

    private string WriteSeedFile(string json)
    {
        var path = Path.GetTempFileName();
        File.WriteAllText(path, json);
        _tempFiles.Add(path);
        return path;
    }
}
