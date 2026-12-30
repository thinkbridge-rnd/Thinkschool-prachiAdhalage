using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Collections;
using QuotesApi.Data;
using QuotesApi.Models;

namespace QuotesApi.Tests;

/// <summary>
/// Day 12 read side: GET /api/collections/{id} returns the denormalized
/// read model (quote author and text joined in, item count, newest first),
/// built by GetCollectionDetailsHandler on SQL Server.
/// </summary>
[Collection(SqlServerFixture.CollectionName)]
public class CollectionReadModelTests
{
    private static readonly TestIdentity CollectionEditor =
        new("collection-editor", "quotes.write");

    private static readonly DateTimeOffset T0 =
        new(2026, 12, 19, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task GetCollection_ReturnsQuoteAuthorAndTextNewestFirst()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();
        int collectionId, olderId, newerId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
            var older = Quote.Create("Seneca", "Luck is preparation.", "owner-1", T0).Value!;
            var newer = Quote.Create("Rumi", "What you seek is seeking you.", "owner-1", T0).Value!;
            db.Quotes.AddRange(older, newer);
            await db.SaveChangesAsync();

            var collection = new Collection("Favourites", 1);
            collection.AddItem(older.Id, T0);
            collection.AddItem(newer.Id, T0.AddMinutes(5));
            db.Collections.Add(collection);
            await db.SaveChangesAsync();

            (collectionId, olderId, newerId) = (collection.Id, older.Id, newer.Id);
        }

        using var response = await client.GetAsync($"/api/collections/{collectionId}");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.GetProperty("id").GetInt32().Should().Be(collectionId);
        body.GetProperty("name").GetString().Should().Be("Favourites");
        body.GetProperty("ownerId").GetInt32().Should().Be(1);
        body.GetProperty("itemCount").GetInt32().Should().Be(2);

        var items = body.GetProperty("items").EnumerateArray().ToList();
        items.Should().HaveCount(2);

        items[0].GetProperty("quoteId").GetInt32().Should().Be(newerId);
        items[0].GetProperty("author").GetString().Should().Be("Rumi");
        items[0].GetProperty("text").GetString().Should().Be("What you seek is seeking you.");
        items[0].GetProperty("addedAt").GetDateTimeOffset().Should().Be(T0.AddMinutes(5));

        items[1].GetProperty("quoteId").GetInt32().Should().Be(olderId);
        items[1].GetProperty("author").GetString().Should().Be("Seneca");
    }

    [Fact]
    public async Task GetCollection_LeavesOutSoftDeletedQuotes()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();
        int collectionId, keptId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
            var kept = Quote.Create("Kept Author", "Still here.", "owner-1", T0).Value!;
            var deleted = Quote.Create("Gone Author", "Soft-deleted.", "owner-1", T0).Value!;
            db.Quotes.AddRange(kept, deleted);
            await db.SaveChangesAsync();

            var collection = new Collection("Mixed", 1);
            collection.AddItem(kept.Id, T0);
            collection.AddItem(deleted.Id, T0.AddMinutes(1));
            db.Collections.Add(collection);
            deleted.Delete();
            await db.SaveChangesAsync();

            (collectionId, keptId) = (collection.Id, kept.Id);
        }

        using var response = await client.GetAsync($"/api/collections/{collectionId}");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.GetProperty("itemCount").GetInt32().Should().Be(1);
        var item = body.GetProperty("items").EnumerateArray().Should().ContainSingle().Subject;
        item.GetProperty("quoteId").GetInt32().Should().Be(keptId);
        item.GetProperty("author").GetString().Should().Be("Kept Author");
    }

    [Fact]
    public async Task GetCollection_WithNoItems_ReturnsEmptyItemsAndZeroCount()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();
        int collectionId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
            collectionId = (await IntegrationTestData.AddCollectionAsync(db)).Id;
        }

        using var response = await client.GetAsync($"/api/collections/{collectionId}");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.GetProperty("itemCount").GetInt32().Should().Be(0);
        body.GetProperty("items").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task GetCollection_WithUnknownId_ReturnsNotFoundProblem()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/collections/987654");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        body.GetProperty("title").GetString().Should().Be("Collection not found.");
        body.GetProperty("detail").GetString().Should().Be("Collection 987654 does not exist.");
    }

    [Fact]
    public async Task CommandsThenQuery_CreateAndAddItem_AreVisibleInReadModel()
    {
        await using var factory = new TestWebApplicationFactory(useTestAuthentication: true);
        using var client = factory.CreateClient();
        CollectionEditor.ApplyTo(client.DefaultRequestHeaders);
        int quoteId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
            quoteId = (await IntegrationTestData.AddQuoteAsync(db)).Id;
        }

        // Command 1: create. The 201 body is the read model of the new collection.
        using var created = await client.PostAsJsonAsync(
            "/api/collections", new CreateCollectionRequest("Read after write", 3));
        var createdBody = await created.Content.ReadFromJsonAsync<JsonElement>();
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        createdBody.GetProperty("itemCount").GetInt32().Should().Be(0);
        var collectionId = createdBody.GetProperty("id").GetInt32();
        created.Headers.Location!.ToString().Should().Be($"/api/collections/{collectionId}");

        // Command 2: add the quote.
        using var added = await client.PostAsJsonAsync(
            $"/api/collections/{collectionId}/items", new AddQuoteRequest(quoteId));
        added.StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Query: the read model shows the quote's author and text.
        using var response = await client.GetAsync($"/api/collections/{collectionId}");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("itemCount").GetInt32().Should().Be(1);
        var item = body.GetProperty("items").EnumerateArray().Single();
        item.GetProperty("quoteId").GetInt32().Should().Be(quoteId);
        item.GetProperty("author").GetString().Should().Be("Test Author");
        item.GetProperty("text").GetString().Should().Be("Test quote text.");
    }
}
