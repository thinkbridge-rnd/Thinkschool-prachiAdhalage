using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi;
using QuotesApi.Common;
using QuotesApi.Data;

namespace QuotesApi.Tests;

[Collection(SqlServerFixture.CollectionName)]
public class QuoteExtensionsTests
{
    [Theory]
    [InlineData("/api/quotes?page=0", "page")]
    [InlineData("/api/quotes?size=0", "size")]
    [InlineData("/api/quotes?size=101", "size")]
    public async Task GetQuotes_WithInvalidPagination_ReturnsValidationProblem(
        string path,
        string field)
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(path);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        body.GetProperty("errors").TryGetProperty(field, out _).Should().BeTrue();
    }

    [Theory]
    [InlineData("/api/quotes")]
    [InlineData("/api/quotes?page=1&size=1")]
    [InlineData("/api/quotes?page=1&size=100")]
    public async Task GetQuotes_WithValidPagination_ReturnsOk(string path)
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GetQuotes_WithStoredQuotes_ReturnsRequestedPage()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();
        int firstQuoteId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
            firstQuoteId = (await IntegrationTestData.AddQuoteAsync(db)).Id;
            await IntegrationTestData.AddQuoteAsync(db);
        }

        using var response = await client.GetAsync("/api/quotes?page=1&size=1");
        var quotes = await response.Content.ReadFromJsonAsync<JsonElement>();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        quotes.ValueKind.Should().Be(JsonValueKind.Array);
        quotes.GetArrayLength().Should().Be(1);
        quotes[0].GetProperty("id").GetInt32().Should().Be(firstQuoteId);
    }

    [Theory]
    [InlineData(null, "Some text", "author")]
    [InlineData("Some author", null, "text")]
    public async Task PostQuote_WithInvalidFields_ReturnsValidationProblem(
        string? author,
        string? text,
        string field)
    {
        await using var factory = new TestWebApplicationFactory(
            useTestAuthentication: true);
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/quotes")
        {
            Content = JsonContent.Create(new CreateQuoteRequest(author, text))
        };
        request.Headers.Add(TestAuthHandler.UserIdHeader, "test-user");
        request.Headers.Add(TestAuthHandler.ScopesHeader, "quotes.write");

        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        response.Content.Headers.ContentType!.MediaType
            .Should().Be("application/problem+json");
        body.GetProperty("status").GetInt32().Should().Be(400);
        body.GetProperty("title").GetString().Should().NotBeNullOrWhiteSpace();
        body.GetProperty("type").GetString().Should().NotBeNullOrWhiteSpace();
        body.GetProperty("errors").TryGetProperty(field, out _).Should().BeTrue();
    }

    [Fact]
    public async Task GetQuote_WithExistingId_ReturnsQuote()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();
        int quoteId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
            quoteId = (await IntegrationTestData.AddQuoteAsync(db)).Id;
        }

        using var response = await client.GetAsync($"/api/quotes/{quoteId}");
        var quote = await response.Content.ReadFromJsonAsync<JsonElement>();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        quote.GetProperty("id").GetInt32().Should().Be(quoteId);
        quote.GetProperty("author").GetString().Should().Be("Test Author");
    }

    [Fact]
    public async Task PostQuote_StoresCreatedAtFromClockInUtc()
    {
        // 15:30 in India (+05:30) is 10:00 UTC.
        var clock = new FakeClock
        {
            UtcNow = new DateTimeOffset(2026, 12, 14, 15, 30, 0, TimeSpan.FromHours(5.5))
        };
        var expectedUtc = new DateTime(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc);
        await using var factory = new TestWebApplicationFactory(
            useTestAuthentication: true,
            clockOverride: clock);
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/quotes")
        {
            Content = JsonContent.Create(new CreateQuoteRequest("Seneca", "Luck is preparation."))
        };
        request.Headers.Add(TestAuthHandler.UserIdHeader, "test-user");
        request.Headers.Add(TestAuthHandler.ScopesHeader, "quotes.write");

        using var response = await client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        body.GetProperty("createdAt").GetString().Should().Be("2026-12-14T10:00:00Z");

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
        var stored = await db.Quotes.AsNoTracking()
            .SingleAsync(q => q.Id == body.GetProperty("id").GetInt32());
        stored.CreatedAt.Should().Be(expectedUtc);
    }

    [Fact]
    public async Task GetQuote_ReturnsCreatedAtMarkedAsUtc()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();
        int quoteId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
            quoteId = (await IntegrationTestData.AddQuoteAsync(db)).Id;
        }

        // Read back in a fresh scope so the value really comes from SQL Server.
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
            var stored = await db.Quotes.AsNoTracking().SingleAsync(q => q.Id == quoteId);
            stored.CreatedAt!.Value.Kind.Should().Be(DateTimeKind.Utc);
        }

        using var response = await client.GetAsync($"/api/quotes/{quoteId}");
        var quote = await response.Content.ReadFromJsonAsync<JsonElement>();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        quote.GetProperty("createdAt").GetString().Should().Be("2026-12-14T10:00:00Z");
    }

    [Fact]
    public async Task GetQuote_WithUnknownId_ReturnsNotFound()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/quotes/987654");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task TestHostStartup_AppliesEfCoreMigrations()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();

        var appliedMigrations = (await db.Database.GetAppliedMigrationsAsync()).ToList();

        // Only the SQL Server migration set owned by the test assembly may be applied.
        appliedMigrations.Should().HaveCount(6);
        appliedMigrations[0].Should().EndWith("_InitialSqlServer");
        appliedMigrations[1].Should().EndWith("_AddQuoteCreatedAt");
        appliedMigrations[2].Should().EndWith("_AddQuoteAuthorIndex");
        appliedMigrations[3].Should().EndWith("_AddQuoteNotifications"); // Day 18
        appliedMigrations[4].Should().EndWith("_AddServiceBusMessaging"); // Day 19
        appliedMigrations[5].Should().EndWith("_AddOutboxQuoteRelationship"); // Day 20
        appliedMigrations.Should().BeEquivalentTo(db.Database.GetMigrations());
        (await db.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
        db.Database.ProviderName.Should().Be("Microsoft.EntityFrameworkCore.SqlServer");
    }
}
