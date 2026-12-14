using QuotesApi.Collections;
using QuotesApi.Data;
using QuotesApi.Models;

namespace QuotesApi.Tests;

internal static class IntegrationTestData
{
    public static async Task<Quote> AddQuoteAsync(
        QuotesDbContext db,
        string ownerId = "test-owner")
    {
        var quote = Quote.Create("Test Author", "Test quote text.", ownerId,
            new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero))
            .Value!;
        db.Quotes.Add(quote);
        await db.SaveChangesAsync();
        return quote;
    }

    public static async Task<Collection> AddCollectionAsync(
        QuotesDbContext db,
        string name = "Test collection",
        int ownerId = 1)
    {
        var collection = new Collection(name, ownerId);
        db.Collections.Add(collection);
        await db.SaveChangesAsync();
        return collection;
    }
}
