using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Data;
using QuotesApi.Messaging;

namespace QuotesApi.Tests;

/// <summary>
/// Day 19: POST /api/quotes -> outbox (same transaction) -> publisher ->
/// QuoteCreated handled by the email and audit consumers. Uses the in-memory
/// transport (no Azure) against a real SQL Server, so the outbox, the
/// ProcessedMessages primary key and the AuditLogs unique index are the real
/// ones. Real JWT login (test@example.com is seeded in Development).
/// </summary>
[Collection(SqlServerFixture.CollectionName)]
public class QuoteMessagingTests
{
    private const string TestEmail = "test@example.com";
    private const string TestPassword = "TestPassword123!";

    [Fact]
    public async Task CreateQuote_PublishesQuoteCreated_AuditLogsIt_AndEmailsTheOwner()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = await LoggedInClientAsync(factory);

        using var response = await client.PostAsJsonAsync("/api/quotes",
            new { author = "Ada Lovelace", text = "That brain of mine is something more than merely mortal." });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var quoteId = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetInt32();

        var outbox = await WaitForAsync(async () =>
        {
            var m = await SingleOutboxAsync(factory);
            return m.Status == OutboxMessageStatus.Published ? m : null;
        });
        outbox.Type.Should().Be(MessageTypes.QuoteCreated);
        outbox.Attempts.Should().Be(1);
        outbox.CorrelationId.Should().NotBeNullOrEmpty();

        var @event = JsonSerializer.Deserialize<QuoteCreatedV1>(outbox.Payload, MessageJson.Options)!;
        @event.EventId.Should().Be(outbox.Id);
        @event.QuoteId.Should().Be(quoteId);
        @event.Author.Should().Be("Ada Lovelace");

        var sent = factory.EmailSender.Sent.Should().ContainSingle().Subject;
        sent.To.Should().Be(TestEmail);
        sent.Subject.Should().Be($"New quote added (#{quoteId})");

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
        var audit = await db.AuditLogs.AsNoTracking().SingleAsync();
        audit.QuoteId.Should().Be(quoteId);
        audit.MessageId.Should().Be(outbox.Id.ToString());
        audit.EventType.Should().Be(MessageTypes.QuoteCreated);

        var processed = await db.ProcessedMessages.AsNoTracking().ToListAsync();
        processed.Select(p => p.Consumer).Should().BeEquivalentTo(
            [QuoteCreatedAuditHandler.Name, QuoteCreatedEmailHandler.Name]);
        processed.Should().OnlyContain(p => p.MessageId == outbox.Id.ToString());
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
    public async Task CreateQuote_WhenEmailIsDown_Returns201_AuditStillRecorded_RowKeptForRetry()
    {
        var failing = new FailingEmailSender();
        await using var factory = new TestWebApplicationFactory(emailSender: failing);
        using var client = await LoggedInClientAsync(factory);

        using var response = await client.PostAsJsonAsync("/api/quotes",
            new { author = "Author", text = "Saved even when email is down." });

        response.StatusCode.Should().Be(HttpStatusCode.Created);

        var row = await WaitForAsync(async () =>
        {
            var m = await SingleOutboxAsync(factory);
            return m.Attempts >= 1 ? m : null;
        });
        row.Status.Should().Be(OutboxMessageStatus.Pending, "it is retried with backoff, not dropped");
        row.LastError.Should().Contain(QuoteCreatedEmailHandler.Name).And.Contain("Simulated email provider outage");
        row.NextAttemptAt.Should().BeAfter(row.CreatedAt);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
        (await db.AuditLogs.CountAsync()).Should().Be(1, "the audit consumer does not depend on email");
        (await db.ProcessedMessages.Select(p => p.Consumer).ToListAsync())
            .Should().Equal(QuoteCreatedAuditHandler.Name);
    }

    [Fact]
    public async Task CreateQuote_RetriedAfterEmailFailure_SendsOneEmail_AndWritesOneAuditRow()
    {
        // Email fails once; the outbox retries (backoff 0) and the event is
        // delivered to BOTH consumers again. Audit already has it: dedupe on
        // MessageId means the second delivery changes nothing.
        var flaky = new FlakyEmailSender(failures: 1);
        await using var factory = new TestWebApplicationFactory(
            emailSender: flaky,
            settings: new Dictionary<string, string?> { ["Outbox:RetryBaseDelay"] = "00:00:00" });
        using var client = await LoggedInClientAsync(factory);

        using var response = await client.PostAsJsonAsync("/api/quotes",
            new { author = "Author", text = "Delivered twice, handled once." });
        response.StatusCode.Should().Be(HttpStatusCode.Created);

        var row = await WaitForAsync(async () =>
        {
            var m = await SingleOutboxAsync(factory);
            return m.Status == OutboxMessageStatus.Published ? m : null;
        });
        row.Attempts.Should().Be(2);
        flaky.Calls.Should().Be(2);
        flaky.Sent.Should().ContainSingle();

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
        (await db.AuditLogs.CountAsync()).Should().Be(1);
        (await db.ProcessedMessages.CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task SameMessageDeliveredTwice_EachConsumerHandlesItOnce()
    {
        await using var factory = new TestWebApplicationFactory();
        var quoteId = await CreateQuoteDirectlyAsync(factory, ownerEmail: TestEmail);
        var message = QuoteCreatedMessage(quoteId, ownerId: await UserIdAsync(factory, TestEmail));

        var first = await HandleAsync<QuoteCreatedAuditHandler>(factory, message);
        var second = await HandleAsync<QuoteCreatedAuditHandler>(factory, message with { DeliveryCount = 2 });
        var firstEmail = await HandleAsync<QuoteCreatedEmailHandler>(factory, message);
        var secondEmail = await HandleAsync<QuoteCreatedEmailHandler>(factory, message with { DeliveryCount = 2 });

        first.Outcome.Should().Be(MessageOutcome.Completed);
        second.Outcome.Should().Be(MessageOutcome.Duplicate);
        firstEmail.Outcome.Should().Be(MessageOutcome.Completed);
        secondEmail.Outcome.Should().Be(MessageOutcome.Duplicate);

        factory.EmailSender.Sent.Should().ContainSingle();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
        (await db.AuditLogs.CountAsync(a => a.MessageId == message.MessageId)).Should().Be(1);
    }

    [Fact]
    public async Task SameMessageHandledConcurrently_PrimaryKeyLetsOnlyOneAuditRowIn()
    {
        // Two competing consumers holding the same message at once (e.g. a
        // lock expired mid-handling): both pass the "already processed?"
        // check, the database primary key decides.
        await using var factory = new TestWebApplicationFactory();
        var quoteId = await CreateQuoteDirectlyAsync(factory, ownerEmail: TestEmail);
        var message = QuoteCreatedMessage(quoteId, ownerId: "1");

        var results = await Task.WhenAll(Enumerable.Range(0, 5)
            .Select(_ => HandleAsync<QuoteCreatedAuditHandler>(factory, message)));

        results.Count(r => r.Outcome == MessageOutcome.Completed).Should().Be(1);
        results.Count(r => r.Outcome == MessageOutcome.Duplicate).Should().Be(4);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
        (await db.AuditLogs.CountAsync()).Should().Be(1);
        (await db.ProcessedMessages.CountAsync()).Should().Be(1);
    }

    [Theory]
    [InlineData("invalid-json", DeadLetterReasons.InvalidPayload)]
    [InlineData("bad-quote-id", DeadLetterReasons.InvalidPayload)]
    [InlineData("unknown-type", DeadLetterReasons.UnsupportedMessageType)]
    public async Task PoisonMessage_IsDeadLettered_ByBothConsumers_AndWritesNothing(string kind, string reason)
    {
        await using var factory = new TestWebApplicationFactory();
        var poison = MessagingDevEndpoints.CreatePoison(kind, DateTimeOffset.UtcNow)!;
        var message = new InboundMessage(poison.MessageId, poison.Subject, poison.Body, 1, poison.CorrelationId);

        var audit = await HandleAsync<QuoteCreatedAuditHandler>(factory, message);
        var email = await HandleAsync<QuoteCreatedEmailHandler>(factory, message);

        audit.Outcome.Should().Be(MessageOutcome.DeadLetter);
        audit.Reason.Should().Be(reason);
        email.Outcome.Should().Be(MessageOutcome.DeadLetter);
        email.Reason.Should().Be(reason);

        factory.EmailSender.Sent.Should().BeEmpty();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
        (await db.AuditLogs.CountAsync()).Should().Be(0);
        (await db.ProcessedMessages.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task EventForUnknownQuote_EmailDeadLetters_AuditRecords()
    {
        await using var factory = new TestWebApplicationFactory();
        var poison = MessagingDevEndpoints.CreatePoison("unknown-quote", DateTimeOffset.UtcNow)!;
        var message = new InboundMessage(poison.MessageId, poison.Subject, poison.Body, 1, poison.CorrelationId);

        var email = await HandleAsync<QuoteCreatedEmailHandler>(factory, message);
        var audit = await HandleAsync<QuoteCreatedAuditHandler>(factory, message);

        email.Outcome.Should().Be(MessageOutcome.DeadLetter);
        email.Reason.Should().Be(DeadLetterReasons.QuoteNotFound);
        audit.Outcome.Should().Be(MessageOutcome.Completed);
        factory.EmailSender.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task CreateQuote_WithInvalidBody_QueuesNothing()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = await LoggedInClientAsync(factory);

        using var response = await client.PostAsJsonAsync("/api/quotes", new { author = "", text = "" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await CountOutboxAsync(factory)).Should().Be(0);
    }

    [Fact]
    public async Task CreateQuote_WithoutToken_QueuesNothing()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync("/api/quotes", new { author = "A", text = "B" });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await CountOutboxAsync(factory)).Should().Be(0);
    }

    [Fact]
    public async Task CreateQuote_ForOwnerWithoutLocalUser_IsAudited_ButNoEmailIsSent()
    {
        // An Entra token's NameIdentifier is the "sub" claim, not a Users.Id.
        await using var factory = new TestWebApplicationFactory(useTestAuthentication: true);
        using var client = factory.CreateClient();
        new TestIdentity("entra-sub-AbC123", "quotes.write").ApplyTo(client.DefaultRequestHeaders);

        using var response = await client.PostAsJsonAsync("/api/quotes", new { author = "A", text = "B" });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        await WaitForAsync(async () =>
        {
            var m = await SingleOutboxAsync(factory);
            return m.Status == OutboxMessageStatus.Published ? m : null;
        });

        factory.EmailSender.Sent.Should().BeEmpty();
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
        (await db.AuditLogs.SingleAsync()).OwnerId.Should().Be("entra-sub-AbC123");
        (await db.ProcessedMessages.CountAsync()).Should().Be(2, "the email consumer records the skip too");
    }

    private static InboundMessage QuoteCreatedMessage(int quoteId, string ownerId)
    {
        var eventId = Guid.NewGuid();
        var body = MessageJson.Serialize(new QuoteCreatedV1(
            eventId, quoteId, ownerId, "Author", "Text", DateTimeOffset.UtcNow));
        return new InboundMessage(eventId.ToString(), MessageTypes.QuoteCreated, BinaryData.FromString(body), 1, "test");
    }

    private static async Task<HandleResult> HandleAsync<THandler>(TestWebApplicationFactory factory, InboundMessage message)
        where THandler : IMessageHandler
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<THandler>().HandleAsync(message, CancellationToken.None);
    }

    private static async Task<int> CreateQuoteDirectlyAsync(TestWebApplicationFactory factory, string ownerEmail)
    {
        var ownerId = await UserIdAsync(factory, ownerEmail);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
        var quote = QuotesApi.Models.Quote.Create("Author", "Text", ownerId, DateTimeOffset.UtcNow).Value!;
        db.Quotes.Add(quote); // no outbox row: these tests deliver messages by hand
        await db.SaveChangesAsync();
        return quote.Id;
    }

    private static async Task<string> UserIdAsync(TestWebApplicationFactory factory, string email)
    {
        using var _ = factory.CreateClient(); // starts the host (migrations, seeded user)
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
        return (await db.Users.SingleAsync(u => u.Email == email)).Id.ToString();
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

    private static async Task<OutboxMessage> SingleOutboxAsync(TestWebApplicationFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
        return await db.OutboxMessages.AsNoTracking().SingleAsync();
    }

    private static async Task<int> CountOutboxAsync(TestWebApplicationFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<QuotesDbContext>();
        return await db.OutboxMessages.CountAsync();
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
