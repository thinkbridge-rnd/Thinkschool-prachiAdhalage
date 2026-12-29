using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Collections;
using QuotesApi.Data;

namespace QuotesApi.Tests;

/// <summary>
/// Every mutating collections endpoint requires the "can-edit-collections"
/// policy: anonymous callers get 401, authenticated callers without the
/// quotes.write scope get 403, and callers with the scope succeed.
/// </summary>
[Collection(SqlServerFixture.CollectionName)]
public class CollectionAuthorizationTests
{
    private const string QuotesWriteScope = "quotes.write";

    // The four mutating endpoints. Ids do not need to exist: authorization runs
    // before the handler, so a 401/403 also proves the handler never executed.
    public static TheoryData<string, string> MutatingEndpoints => new()
    {
        { "POST", "/api/collections" },
        { "POST", "/api/collections/987654/items" },
        { "DELETE", "/api/collections/987654/items/42" },
        { "DELETE", "/api/collections/987654" },
    };

    [Theory]
    [MemberData(nameof(MutatingEndpoints))]
    public async Task MutatingEndpoint_WithoutAuthentication_Returns401(
        string method, string path)
    {
        // Real JWT schemes (no test authentication) and no Authorization header.
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();

        using var response = await client.SendAsync(BuildRequest(method, path));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [MemberData(nameof(MutatingEndpoints))]
    public async Task MutatingEndpoint_WithoutQuotesWriteScope_Returns403(
        string method, string path)
    {
        await using var factory = new TestWebApplicationFactory(
            useTestAuthentication: true);
        using var client = factory.CreateClient();

        using var request = BuildRequest(method, path);
        new TestIdentity("reader-without-scope").ApplyTo(request.Headers);
        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task CreateCollection_WithoutAuthentication_Returns401_AndPersistsNothing()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync(
            "/api/collections",
            new CreateCollectionRequest("Anonymous collection", 1));

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await CollectionCountAsync(factory)).Should().Be(0);
    }

    [Fact]
    public async Task CreateCollection_WithoutQuotesWriteScope_Returns403_AndPersistsNothing()
    {
        await using var factory = new TestWebApplicationFactory(
            useTestAuthentication: true);
        using var client = factory.CreateClient();

        using var request = BuildRequest("POST", "/api/collections");
        new TestIdentity("reader-without-scope").ApplyTo(request.Headers);
        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await CollectionCountAsync(factory)).Should().Be(0);
    }

    [Fact]
    public async Task CreateCollection_WithQuotesWriteScope_Returns201()
    {
        await using var factory = new TestWebApplicationFactory(
            useTestAuthentication: true);
        using var client = factory.CreateClient();

        using var request = BuildRequest("POST", "/api/collections");
        new TestIdentity("editor", QuotesWriteScope).ApplyTo(request.Headers);
        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        body.GetProperty("name").GetString().Should().Be("Authorized collection");
        (await CollectionCountAsync(factory)).Should().Be(1);
    }

    [Fact]
    public async Task DeleteCollection_WithoutQuotesWriteScope_Returns403_AndCollectionRemains()
    {
        await using var factory = new TestWebApplicationFactory(
            useTestAuthentication: true);
        using var client = factory.CreateClient();
        int collectionId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
            collectionId = (await IntegrationTestData.AddCollectionAsync(db)).Id;
        }

        using var request = BuildRequest("DELETE", $"/api/collections/{collectionId}");
        new TestIdentity("reader-without-scope").ApplyTo(request.Headers);
        using var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await CollectionCountAsync(factory)).Should().Be(1);
    }

    [Fact]
    public async Task GetCollection_WithoutAuthentication_IsStillAllowed()
    {
        // Reads stay public; only mutating endpoints are locked down.
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/collections/987654");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private static HttpRequestMessage BuildRequest(string method, string path)
    {
        var request = new HttpRequestMessage(new HttpMethod(method), path);

        if (path == "/api/collections")
            request.Content = JsonContent.Create(
                new CreateCollectionRequest("Authorized collection", 1));
        else if (method == "POST")
            request.Content = JsonContent.Create(new AddQuoteRequest(1));

        return request;
    }

    private static async Task<int> CollectionCountAsync(TestWebApplicationFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
        return await db.Collections.CountAsync();
    }
}
