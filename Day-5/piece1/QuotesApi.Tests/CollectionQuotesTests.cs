using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Data;

namespace QuotesApi.Tests;

/// <summary>
/// Behaviour of GET /api/collections/{id}/quotes. These tests check what the
/// endpoint returns, not how many queries it runs, so they hold for both the
/// N+1 version and the fixed version.
/// </summary>
[Collection(SqlServerFixture.CollectionName)]
public class CollectionQuotesTests
{
    [Fact]
    public async Task GetCollectionQuotes_ReturnsQuotesInTheOrderTheyWereAdded()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();
        int collectionId;
        int[] expectedOrder;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
            var first = await IntegrationTestData.AddQuoteAsync(db);
            var second = await IntegrationTestData.AddQuoteAsync(db);
            var third = await IntegrationTestData.AddQuoteAsync(db);
            var collection = await IntegrationTestData.AddCollectionAsync(db);

            // Added out of id order, so the result order must come from AddedAt.
            collection.AddItem(third.Id, DateTimeOffset.UnixEpoch.AddMinutes(1));
            collection.AddItem(first.Id, DateTimeOffset.UnixEpoch.AddMinutes(2));
            collection.AddItem(second.Id, DateTimeOffset.UnixEpoch.AddMinutes(3));
            await db.SaveChangesAsync();

            collectionId = collection.Id;
            expectedOrder = [third.Id, first.Id, second.Id];
        }

        using var response = await client.GetAsync(
            $"/api/collections/{collectionId}/quotes");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.EnumerateArray()
            .Select(quote => quote.GetProperty("id").GetInt32())
            .Should().Equal(expectedOrder);
    }

    [Fact]
    public async Task GetCollectionQuotes_WithEmptyCollection_ReturnsEmptyList()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();
        int collectionId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
            collectionId = (await IntegrationTestData.AddCollectionAsync(db)).Id;
        }

        using var response = await client.GetAsync(
            $"/api/collections/{collectionId}/quotes");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task GetCollectionQuotes_WithUnknownCollection_ReturnsNotFound()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/collections/987654/quotes");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
