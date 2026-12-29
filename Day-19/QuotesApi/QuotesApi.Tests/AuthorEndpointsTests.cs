using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Authors;
using QuotesApi.Data;
using QuotesApi.Models;

namespace QuotesApi.Tests;

/// <summary>
/// GET /api/authors/quotes: correct grouping/paging through the endpoint.
/// Day 12: the endpoint reads through Dapper, which runs on the raw
/// DbConnection and so bypasses EF interceptors. The "exactly ONE SQL
/// command" check therefore moved to AuthorQuotesReaderParityTests, which
/// counts the commands of each reader directly.
/// </summary>
[Collection(SqlServerFixture.CollectionName)]
public class AuthorEndpointsTests
{
    private static readonly DateTimeOffset Created =
        new(2026, 12, 18, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task GetAuthorsQuotes_ReturnsPageOfAuthorsWithTheirQuotes()
    {
        await using var app = new TestWebApplicationFactory();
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

        var page1 = (await client.GetFromJsonAsync<List<AuthorWithQuotes>>(
            "/api/authors/quotes?page=1&size=2"))!;

        var page2 = (await client.GetFromJsonAsync<List<AuthorWithQuotes>>(
            "/api/authors/quotes?page=2&size=2"))!;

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
}
