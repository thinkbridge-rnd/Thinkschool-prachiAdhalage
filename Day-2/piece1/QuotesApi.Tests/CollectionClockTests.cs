using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Collections;
using QuotesApi.Common;
using QuotesApi.Data;

namespace QuotesApi.Tests;

public class CollectionClockTests
{
    [Fact]
    public async Task AddItem_UsesInjectedFakeClock_AndStoresItsTimeAsAddedAt()
    {
        // Arrange: a fixed time that cannot be "now", given to the container.
        var fakeTime = new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero);
        var fakeClock = new FakeClock { UtcNow = fakeTime };
        await using var factory = new TestWebApplicationFactory(clock: fakeClock);
        using var client = factory.CreateClient();

        // The container now hands out the fake instead of SystemClock.
        Assert.Same(fakeClock, factory.Services.GetRequiredService<IClock>());

        var quoteId = await CreateAndGetIdAsync(
            client, "/api/quotes", new CreateQuoteRequest("Author", "Quote text"));
        var collectionId = await CreateAndGetIdAsync(
            client, "/api/collections", new CreateCollectionRequest("Clock collection", 1));

        // Act: the endpoint takes the time from IClock.
        using var response = await client.PostAsJsonAsync(
            $"/api/collections/{collectionId}/items",
            new AddQuoteRequest(quoteId));

        // Assert: the stored addedAt is exactly the fake time.
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
        var stored = await db.Collections
            .Include(collection => collection.Items)
            .SingleAsync(collection => collection.Id == collectionId);

        var item = Assert.Single(stored.Items);
        Assert.Equal(quoteId, item.QuoteId);
        Assert.Equal(fakeTime, item.AddedAt);
    }

    private static async Task<int> CreateAndGetIdAsync<T>(
        HttpClient client, string path, T body)
    {
        using var response = await client.PostAsJsonAsync(path, body);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        return json.GetProperty("id").GetInt32();
    }
}
