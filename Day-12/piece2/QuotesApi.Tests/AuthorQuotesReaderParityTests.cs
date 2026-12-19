using System.Data.Common;
using FluentAssertions;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Authors;
using QuotesApi.Data;
using QuotesApi.Models;

namespace QuotesApi.Tests;

/// <summary>
/// Day 12: the Dapper reader must return exactly what the EF reader returns
/// (same authors, same order, same quotes), on SQL Server. Before comparing
/// speed, prove the two implementations are the same query.
/// </summary>
[Collection(SqlServerFixture.CollectionName)]
public class AuthorQuotesReaderParityTests
{
    private static readonly DateTimeOffset Created =
        new(2026, 12, 19, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task EfAndDapperReaders_ReturnIdenticalPages()
    {
        await using var factory = new TestWebApplicationFactory();
        await SeedAsync(factory);

        using var scope = factory.Services.CreateScope();
        var ef = scope.ServiceProvider.GetRequiredService<EfAuthorQuotesReader>();
        var dapper = scope.ServiceProvider.GetRequiredService<IAuthorQuotesReader>();
        dapper.Should().BeOfType<DapperAuthorQuotesReader>("the app reads through Dapper");

        // Normal pages, a partial last page, one big page and a page past the end.
        foreach (var (page, size) in new[] { (1, 2), (2, 2), (3, 2), (1, 100), (9, 2) })
        {
            var fromEf = await ef.GetPageAsync(page, size, CancellationToken.None);
            var fromDapper = await dapper.GetPageAsync(page, size, CancellationToken.None);

            fromDapper.Should().BeEquivalentTo(
                fromEf,
                options => options.WithStrictOrdering(),
                $"page {page}, size {size} must match");
        }

        var all = await dapper.GetPageAsync(1, 100, CancellationToken.None);
        all.Select(a => a.Author).Should().Equal("Alice", "Bob", "Carol", "Dave");
        all.Single(a => a.Author == "Alice").Quotes.Select(q => q.Text)
            .Should().Equal("A1", "A2", "A3");
    }

    [Fact]
    public async Task EfReader_SendsExactlyOneSqlCommandPerPage()
    {
        var counter = new CommandCounter();
        await using var factory = new TestWebApplicationFactory();
        await using var app = factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
                services.ConfigureDbContext<QuotesDbContext>(options =>
                    options.AddInterceptors(counter))));
        await SeedAsync(app);

        using var scope = app.Services.CreateScope();
        var ef = scope.ServiceProvider.GetRequiredService<EfAuthorQuotesReader>();

        counter.Reset();
        var page = await ef.GetPageAsync(1, 2, CancellationToken.None);

        page.Should().HaveCount(2);
        counter.Count.Should().Be(1, "the author page is a subquery, not N+1 round trips");
    }

    private static async Task SeedAsync<T>(
        Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<T> factory)
        where T : class
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();

        // Inserted out of alphabetical order on purpose; one at a time so Ids
        // follow the text order inside each author.
        foreach (var (author, text) in new[]
        {
            ("Carol", "C1"), ("Alice", "A1"), ("Dave", "D1"), ("Alice", "A2"),
            ("Bob", "B1"), ("Carol", "C2"), ("Alice", "A3"), ("Dave", "D2"),
        })
        {
            db.Quotes.Add(Quote.Create(author, text, "owner", Created).Value!);
            await db.SaveChangesAsync();
        }

        // Soft-deleted: an author with only a deleted quote must not appear at
        // all, and a deleted quote of a live author must not be listed.
        var onlyDeleted = Quote.Create("Aaron", "gone", "owner", Created).Value!;
        var aliceDeleted = Quote.Create("Alice", "A-deleted", "owner", Created).Value!;
        onlyDeleted.Delete();
        aliceDeleted.Delete();
        db.Quotes.AddRange(onlyDeleted, aliceDeleted);
        await db.SaveChangesAsync();
    }

    private sealed class CommandCounter : DbCommandInterceptor
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void Reset() => Interlocked.Exchange(ref _count, 0);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _count);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
