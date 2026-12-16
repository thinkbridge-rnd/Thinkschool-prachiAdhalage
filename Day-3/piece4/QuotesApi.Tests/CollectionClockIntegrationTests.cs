using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Common;
using QuotesApi.Collections;
using QuotesApi.Data;
using QuotesApi.Models;

namespace QuotesApi.Tests;

[Collection(SqlServerFixture.CollectionName)]
public class CollectionExtensionsTests
{
    // Write endpoints require the "can-edit-collections" policy, so these
    // tests call them as an authenticated user holding the quotes.write scope.
    private static readonly TestIdentity CollectionEditor =
        new("collection-editor", "quotes.write");

    private static HttpClient CreateEditorClient(TestWebApplicationFactory factory)
    {
        var client = factory.CreateClient();
        CollectionEditor.ApplyTo(client.DefaultRequestHeaders);
        return client;
    }
    [Theory]
    [InlineData("", 1)]
    [InlineData("Valid name", 0)]
    public async Task CreateCollection_WithInvalidValues_ReturnsValidationProblem(
        string name,
        int ownerId)
    {
        await using var factory = new TestWebApplicationFactory(
            useTestAuthentication: true);
        using var client = CreateEditorClient(factory);

        using var response = await client.PostAsJsonAsync(
            "/api/collections", new CreateCollectionRequest(name, ownerId));
        using var body = await response.Content.ReadFromJsonAsync<JsonDocument>();

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType
            .Should().Be("application/problem+json");
        body!.RootElement.GetProperty("status").GetInt32().Should().Be(400);
        body.RootElement.GetProperty("title").GetString().Should().NotBeNullOrWhiteSpace();
        body.RootElement.GetProperty("type").GetString().Should().NotBeNullOrWhiteSpace();
        body.RootElement.GetProperty("errors")
            .TryGetProperty("collection", out _).Should().BeTrue();
    }

    [Fact]
    public async Task CreateCollection_WithValidRequest_PersistsCollection()
    {
        await using var factory = new TestWebApplicationFactory(
            useTestAuthentication: true);
        using var client = CreateEditorClient(factory);

        using var response = await client.PostAsJsonAsync(
            "/api/collections",
            new CreateCollectionRequest("Created collection", 17));
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        body.GetProperty("name").GetString().Should().Be("Created collection");
        body.GetProperty("ownerId").GetInt32().Should().Be(17);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
        var persisted = await db.Collections.SingleAsync();
        persisted.Name.Should().Be("Created collection");
        persisted.OwnerId.Should().Be(17);
    }

    [Fact]
    public async Task GetCollection_WithExistingId_ReturnsCollection()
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
            $"/api/collections/{collectionId}");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.GetProperty("id").GetInt32().Should().Be(collectionId);
        body.GetProperty("name").GetString().Should().Be("Test collection");
    }

    [Fact]
    public async Task GetCollection_WithUnknownId_ReturnsNotFound()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/collections/987654");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AddItem_UsesInjectedFakeClockAndPersistsTimestamp()
    {
        var fixedTime = new DateTimeOffset(
            2026, 12, 9, 10, 30, 0, TimeSpan.Zero);
        var clock = new FakeClock { UtcNow = fixedTime };
        await using var factory = new TestWebApplicationFactory(
            useBlockingCollectionRepository: false,
            clockOverride: clock,
            useTestAuthentication: true);
        using var client = CreateEditorClient(factory);

        int collectionId;
        int quoteId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
            var collection = new Collection("Clock collection", 1);
            var quote = Quote.Create("Author", "Quote text", "owner-1").Value!;

            db.Collections.Add(collection);
            db.Quotes.Add(quote);
            await db.SaveChangesAsync();
            collectionId = collection.Id;
            quoteId = quote.Id;
        }

        using var response = await client.PostAsJsonAsync(
            $"/api/collections/{collectionId}/items",
            new AddQuoteRequest(quoteId));

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var verificationScope = factory.Services.CreateScope();
        var verificationDb = verificationScope.ServiceProvider
            .GetRequiredService<QuotesDbContext>();
        var persisted = await verificationDb.Collections
            .Include(collection => collection.Items)
            .SingleAsync(collection => collection.Id == collectionId);

        persisted.Items.Should().ContainSingle()
            .Which.AddedAt.Should().Be(fixedTime);
    }

    [Fact]
    public async Task AddItem_WithUnknownCollection_ReturnsNotFound()
    {
        await using var factory = new TestWebApplicationFactory(
            useTestAuthentication: true);
        using var client = CreateEditorClient(factory);

        using var response = await client.PostAsJsonAsync(
            "/api/collections/987654/items",
            new AddQuoteRequest(1));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AddItem_WithUnknownQuote_ReturnsNotFoundMessage()
    {
        await using var factory = new TestWebApplicationFactory(
            useTestAuthentication: true);
        using var client = CreateEditorClient(factory);
        int collectionId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
            collectionId = (await IntegrationTestData.AddCollectionAsync(db)).Id;
        }

        using var response = await client.PostAsJsonAsync(
            $"/api/collections/{collectionId}/items",
            new AddQuoteRequest(987654));
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        body.GetProperty("message").GetString().Should().Be("Quote not found.");
    }

    [Fact]
    public async Task AddItem_WithDuplicateQuote_ReturnsConflictAndPreservesSingleItem()
    {
        await using var factory = new TestWebApplicationFactory(
            useTestAuthentication: true);
        using var client = CreateEditorClient(factory);
        int collectionId;
        int quoteId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
            collectionId = (await IntegrationTestData.AddCollectionAsync(db)).Id;
            quoteId = (await IntegrationTestData.AddQuoteAsync(db)).Id;
        }

        using var firstResponse = await client.PostAsJsonAsync(
            $"/api/collections/{collectionId}/items",
            new AddQuoteRequest(quoteId));
        using var duplicateResponse = await client.PostAsJsonAsync(
            $"/api/collections/{collectionId}/items",
            new AddQuoteRequest(quoteId));
        var body = await duplicateResponse.Content.ReadFromJsonAsync<JsonElement>();

        firstResponse.StatusCode.Should().Be(HttpStatusCode.NoContent);
        duplicateResponse.StatusCode.Should().Be(HttpStatusCode.Conflict);
        body.GetProperty("message").GetString()
            .Should().Contain("already exists");

        using var verificationScope = factory.Services.CreateScope();
        var verificationDb = verificationScope.ServiceProvider
            .GetRequiredService<QuotesDbContext>();
        var collection = await verificationDb.Collections
            .Include(value => value.Items)
            .SingleAsync(value => value.Id == collectionId);
        collection.Items.Should().ContainSingle();
    }

    [Fact]
    public async Task RemoveItem_WithExistingQuote_RemovesPersistedItem()
    {
        await using var factory = new TestWebApplicationFactory(
            useTestAuthentication: true);
        using var client = CreateEditorClient(factory);
        int collectionId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
            var collection = await IntegrationTestData.AddCollectionAsync(db);
            collection.AddItem(42, DateTimeOffset.UnixEpoch);
            await db.SaveChangesAsync();
            collectionId = collection.Id;
        }

        using var response = await client.DeleteAsync(
            $"/api/collections/{collectionId}/items/42");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        using var verificationScope = factory.Services.CreateScope();
        var verificationDb = verificationScope.ServiceProvider
            .GetRequiredService<QuotesDbContext>();
        var persisted = await verificationDb.Collections
            .Include(value => value.Items)
            .SingleAsync(value => value.Id == collectionId);
        persisted.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task RemoveItem_WithUnknownQuote_ReturnsNotFound()
    {
        await using var factory = new TestWebApplicationFactory(
            useTestAuthentication: true);
        using var client = CreateEditorClient(factory);
        int collectionId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
            collectionId = (await IntegrationTestData.AddCollectionAsync(db)).Id;
        }

        using var response = await client.DeleteAsync(
            $"/api/collections/{collectionId}/items/987654");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task RemoveItem_WithUnknownCollection_ReturnsNotFound()
    {
        await using var factory = new TestWebApplicationFactory(
            useTestAuthentication: true);
        using var client = CreateEditorClient(factory);

        using var response = await client.DeleteAsync(
            "/api/collections/987654/items/42");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task DeleteCollection_WithExistingId_RemovesCollection()
    {
        await using var factory = new TestWebApplicationFactory(
            useTestAuthentication: true);
        using var client = CreateEditorClient(factory);
        int collectionId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
            collectionId = (await IntegrationTestData.AddCollectionAsync(db)).Id;
        }

        using var response = await client.DeleteAsync(
            $"/api/collections/{collectionId}");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        using var verificationScope = factory.Services.CreateScope();
        var verificationDb = verificationScope.ServiceProvider
            .GetRequiredService<QuotesDbContext>();
        (await verificationDb.Collections
            .AnyAsync(value => value.Id == collectionId)).Should().BeFalse();
    }

    [Fact]
    public async Task DeleteCollection_WithUnknownId_ReturnsNotFound()
    {
        await using var factory = new TestWebApplicationFactory(
            useTestAuthentication: true);
        using var client = CreateEditorClient(factory);

        using var response = await client.DeleteAsync("/api/collections/987654");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
