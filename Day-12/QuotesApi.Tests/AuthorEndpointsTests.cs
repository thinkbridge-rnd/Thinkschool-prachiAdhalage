using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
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
/// GET /api/authors/quotes after the Day 11 fix: correct grouping/paging and
/// exactly ONE SQL command per request, so the N+1 cannot quietly come back.
/// </summary>
[Collection(SqlServerFixture.CollectionName)]
public class AuthorEndpointsTests
{
    private static readonly DateTimeOffset Created =
        new(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task GetAuthorsQuotes_ReturnsPageOfAuthorsWithTheirQuotes_InOneQuery()
    {
        var counter = new CommandCounter();
        await using var factory = new TestWebApplicationFactory();
        await using var app = factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
                services.ConfigureDbContext<QuotesDbContext>(options =>
                    options.AddInterceptors(counter))));
        using var client = app.CreateClient();

        int[] carolIds, aliceIds;
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
            carolIds = await AddQuotesAsync(db, "Carol", "C1", "C2");
            aliceIds = await AddQuotesAsync(db, "Alice", "A1", "A2", "A3");
            await AddQuotesAsync(db, "Bob", "B1");

            // A soft-deleted quote must not appear, and must not create an author.
            var deleted = Quote.Create("Aaron", "gone", "owner", Created).Value!;
            deleted.Delete();
            db.Quotes.Add(deleted);
            await db.SaveChangesAsync();
        }

        counter.Reset();
        var page1 = (await client.GetFromJsonAsync<List<AuthorWithQuotes>>(
            "/api/authors/quotes?page=1&size=2"))!;
        var commandsForOneRequest = counter.Count;

        var page2 = (await client.GetFromJsonAsync<List<AuthorWithQuotes>>(
            "/api/authors/quotes?page=2&size=2"))!;

        commandsForOneRequest.Should().Be(1, "the author page is a subquery, not N+1 round trips");

        page1.Select(a => a.Author).Should().Equal("Alice", "Bob");
        page1[0].QuoteCount.Should().Be(3);
        page1[0].Quotes.Select(q => q.Id).Should().Equal(aliceIds);
        page1[0].Quotes.Select(q => q.Text).Should().Equal("A1", "A2", "A3");
        page1[1].Quotes.Select(q => q.Text).Should().Equal("B1");

        page2.Should().ContainSingle()
            .Which.Quotes.Select(q => q.Id).Should().Equal(carolIds);
    }

    [Theory]
    [InlineData("page=0&size=20")]
    [InlineData("page=1&size=0")]
    [InlineData("page=1&size=101")]
    public async Task GetAuthorsQuotes_WithInvalidPaging_Returns400(string query)
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/api/authors/quotes?{query}");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private static async Task<int[]> AddQuotesAsync(
        QuotesDbContext db, string author, params string[] texts)
    {
        var quotes = texts
            .Select(text => Quote.Create(author, text, "owner", Created).Value!)
            .ToList();

        // One at a time so Ids increase in the same order as the texts.
        foreach (var quote in quotes)
        {
            db.Quotes.Add(quote);
            await db.SaveChangesAsync();
        }

        return quotes.Select(q => q.Id).ToArray();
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
