using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Data;
using QuotesApi.Notifications;

namespace QuotesApi.Tests;

/// <summary>
/// Day 18: POST /api/quotes queues an email to the owner in the outbox, in the
/// quote's transaction, and QuoteNotificationWorker sends it in the background.
/// Real JWT login (test@example.com is seeded in Development), real SQL Server.
/// </summary>
[Collection(SqlServerFixture.CollectionName)]
public class QuoteNotificationTests
{
    private const string TestEmail = "test@example.com";
    private const string TestPassword = "TestPassword123!";

    [Fact]
    public async Task CreateQuote_QueuesOutboxRow_AndWorkerEmailsTheOwner()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = await LoggedInClientAsync(factory);

        using var response = await client.PostAsJsonAsync("/api/quotes",
            new { author = "Ada Lovelace", text = "That brain of mine is something more than merely mortal." });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var quoteId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

        var sent = await WaitForAsync(() => factory.EmailSender.Sent.FirstOrDefault());
        sent.To.Should().Be(TestEmail);
        sent.Subject.Should().Be($"New quote added (#{quoteId})");
        sent.HtmlBody.Should().Contain("Ada Lovelace");

        var row = await WaitForAsync(async () =>
        {
            var n = await SingleNotificationAsync(factory);
            return n.Status == QuoteNotificationStatus.Sent ? n : null;
        });
        row.QuoteId.Should().Be(quoteId);
        row.Recipient.Should().Be(TestEmail);
        row.Attempts.Should().Be(1);
        row.SentAt.Should().NotBeNull();
        row.ProviderMessageId.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task CreateQuote_EncodesUserTextInTheHtmlBody()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = await LoggedInClientAsync(factory);

        using var response = await client.PostAsJsonAsync("/api/quotes",
            new { author = "<b>Mallory</b>", text = "<script>alert('x')</script>" });
        response.StatusCode.Should().Be(HttpStatusCode.Created);

        var sent = await WaitForAsync(() => factory.EmailSender.Sent.FirstOrDefault());
        sent.HtmlBody.Should().NotContain("<script>").And.NotContain("<b>Mallory</b>");
        sent.HtmlBody.Should().Contain("&lt;script&gt;").And.Contain("&lt;b&gt;Mallory&lt;/b&gt;");
    }

    [Fact]
    public async Task CreateQuote_WhenEmailProviderIsDown_StillReturns201_AndKeepsTheRowForRetry()
    {
        var failing = new FailingEmailSender();
        await using var factory = new TestWebApplicationFactory(emailSender: failing);
        using var client = await LoggedInClientAsync(factory);

        using var response = await client.PostAsJsonAsync("/api/quotes",
            new { author = "Author", text = "Saved even when email is down." });

        response.StatusCode.Should().Be(HttpStatusCode.Created);

        var row = await WaitForAsync(async () =>
        {
            var n = await SingleNotificationAsync(factory);
            return n.Attempts >= 1 ? n : null;
        });
        failing.Calls.Should().BeGreaterThanOrEqualTo(1);
        row.Status.Should().Be(QuoteNotificationStatus.Pending, "it is retried with backoff, not dropped");
        row.LastError.Should().Contain("Simulated email provider outage");
        row.NextAttemptAt.Should().BeAfter(row.CreatedAt);
        row.LockedUntil.Should().BeNull();
    }

    [Fact]
    public async Task CreateQuote_WithInvalidBody_QueuesNothing()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = await LoggedInClientAsync(factory);

        using var response = await client.PostAsJsonAsync("/api/quotes", new { author = "", text = "" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await CountNotificationsAsync(factory)).Should().Be(0);
    }

    [Fact]
    public async Task CreateQuote_WithoutToken_QueuesNothing()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync("/api/quotes", new { author = "A", text = "B" });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await CountNotificationsAsync(factory)).Should().Be(0);
    }

    [Fact]
    public async Task CreateQuote_ForOwnerWithoutLocalUser_SavesQuote_WithoutNotification()
    {
        // An Entra token's NameIdentifier is the "sub" claim, not a Users.Id.
        await using var factory = new TestWebApplicationFactory(useTestAuthentication: true);
        using var client = factory.CreateClient();
        new TestIdentity("entra-sub-AbC123", "quotes.write").ApplyTo(client.DefaultRequestHeaders);

        using var response = await client.PostAsJsonAsync("/api/quotes", new { author = "A", text = "B" });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await CountNotificationsAsync(factory)).Should().Be(0);
    }

    private static async Task<HttpClient> LoggedInClientAsync(TestWebApplicationFactory factory)
    {
        var client = factory.CreateClient();
        using var login = await client.PostAsJsonAsync("/api/auth/login",
            new { email = TestEmail, password = TestPassword });
        login.EnsureSuccessStatusCode();

        var token = (await login.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("access_token").GetString();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<QuoteNotification> SingleNotificationAsync(TestWebApplicationFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
        return await db.QuoteNotifications.AsNoTracking().IgnoreQueryFilters().SingleAsync();
    }

    private static async Task<int> CountNotificationsAsync(TestWebApplicationFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
        return await db.QuoteNotifications.IgnoreQueryFilters().CountAsync();
    }

    private static Task<T> WaitForAsync<T>(Func<T?> probe) where T : class =>
        WaitForAsync(() => Task.FromResult(probe()));

    private static async Task<T> WaitForAsync<T>(Func<Task<T?>> probe) where T : class
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (true)
        {
            if (await probe() is { } value)
                return value;
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("Condition was not met within 15 seconds.");
            await Task.Delay(100);
        }
    }
}
