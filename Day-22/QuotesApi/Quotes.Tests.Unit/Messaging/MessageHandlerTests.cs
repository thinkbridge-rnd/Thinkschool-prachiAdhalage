using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using QuotesApi.Messaging;

namespace Quotes.Tests.Unit.Messaging;

/// <summary>
/// Day 19: the two consumers' handlers. Idempotency (dedupe on MessageId)
/// and poison detection, against in-memory SQLite.
/// </summary>
public sealed class MessageHandlerTests
{
    [Fact]
    public async Task Audit_WritesOneRow_AndSkipsTheSameMessageAfterwards()
    {
        await using var f = new SqliteMessagingFixture(new CapturingEmailSender());
        var (quote, row) = await f.AddQuoteWithEventAsync("1");
        var message = SqliteMessagingFixture.ToInbound(row);

        var first = await f.HandleAsync<QuoteCreatedAuditHandler>(message);
        var redelivered = await f.HandleAsync<QuoteCreatedAuditHandler>(message with { DeliveryCount = 2 });

        first.Outcome.Should().Be(MessageOutcome.Completed);
        redelivered.Outcome.Should().Be(MessageOutcome.Duplicate);

        var audit = await f.WithDbAsync(db => db.AuditLogs.AsNoTracking().SingleAsync());
        audit.QuoteId.Should().Be(quote.Id);
        audit.MessageId.Should().Be(row.Id.ToString());
        audit.HandledBy.Should().Be("unit");
        audit.Payload.Should().Be(row.Payload);

        var processed = await f.WithDbAsync(db => db.ProcessedMessages.AsNoTracking().SingleAsync());
        processed.Consumer.Should().Be(QuoteCreatedAuditHandler.Name);
    }

    [Fact]
    public async Task Email_SendsOnce_AndSkipsTheSameMessageAfterwards()
    {
        var email = new CapturingEmailSender();
        await using var f = new SqliteMessagingFixture(email);
        var userId = await f.AddUserAsync("owner@example.com");
        var (quote, row) = await f.AddQuoteWithEventAsync(userId.ToString());
        var message = SqliteMessagingFixture.ToInbound(row);

        (await f.HandleAsync<QuoteCreatedEmailHandler>(message)).Outcome.Should().Be(MessageOutcome.Completed);
        (await f.HandleAsync<QuoteCreatedEmailHandler>(message with { DeliveryCount = 2 }))
            .Outcome.Should().Be(MessageOutcome.Duplicate);

        email.Messages.Should().ContainSingle();
        email.Messages[0].To.Should().Be("owner@example.com");
        email.Messages[0].Subject.Should().Be($"New quote added (#{quote.Id})");
    }

    [Fact]
    public async Task EmailAndAudit_EachKeepTheirOwnDedupeKey()
    {
        // Same MessageId, two consumers: both handle it (one copy each).
        await using var f = new SqliteMessagingFixture(new CapturingEmailSender());
        var userId = await f.AddUserAsync("owner@example.com");
        var (_, row) = await f.AddQuoteWithEventAsync(userId.ToString());
        var message = SqliteMessagingFixture.ToInbound(row);

        (await f.HandleAsync<QuoteCreatedAuditHandler>(message)).Outcome.Should().Be(MessageOutcome.Completed);
        (await f.HandleAsync<QuoteCreatedEmailHandler>(message)).Outcome.Should().Be(MessageOutcome.Completed);

        var consumers = await f.WithDbAsync(db => db.ProcessedMessages.Select(p => p.Consumer).ToListAsync());
        consumers.Should().BeEquivalentTo([QuoteCreatedAuditHandler.Name, QuoteCreatedEmailHandler.Name]);
    }

    [Fact]
    public async Task Email_WhenProviderFails_Throws_AndRecordsNothing_SoTheRedeliveryRetries()
    {
        var email = new CapturingEmailSender { FailuresLeft = 1 };
        await using var f = new SqliteMessagingFixture(email);
        var userId = await f.AddUserAsync("owner@example.com");
        var (_, row) = await f.AddQuoteWithEventAsync(userId.ToString());
        var message = SqliteMessagingFixture.ToInbound(row);

        var first = async () => await f.HandleAsync<QuoteCreatedEmailHandler>(message);
        await first.Should().ThrowAsync<InvalidOperationException>("the consumer worker turns this into Abandon");
        (await f.WithDbAsync(db => db.ProcessedMessages.CountAsync())).Should().Be(0);

        (await f.HandleAsync<QuoteCreatedEmailHandler>(message with { DeliveryCount = 2 }))
            .Outcome.Should().Be(MessageOutcome.Completed);
        email.Messages.Should().ContainSingle();
    }

    [Fact]
    public async Task Email_ForOwnerWithoutLocalEmail_CompletesWithoutSending()
    {
        var email = new CapturingEmailSender();
        await using var f = new SqliteMessagingFixture(email);
        var (_, row) = await f.AddQuoteWithEventAsync("entra-sub-123");

        var result = await f.HandleAsync<QuoteCreatedEmailHandler>(SqliteMessagingFixture.ToInbound(row));

        result.Outcome.Should().Be(MessageOutcome.Completed);
        result.Description.Should().Contain("No local email");
        email.Messages.Should().BeEmpty();
        (await f.WithDbAsync(db => db.ProcessedMessages.CountAsync())).Should().Be(1);
    }

    [Fact]
    public async Task Email_ForQuoteThatDoesNotExist_DeadLetters()
    {
        await using var f = new SqliteMessagingFixture(new CapturingEmailSender());
        var body = MessageJson.Serialize(new QuoteCreatedV1(Guid.NewGuid(), 999, "1", "A", "T", SqliteMessagingFixture.Start));
        var message = new InboundMessage(Guid.NewGuid().ToString(), MessageTypes.QuoteCreated, BinaryData.FromString(body), 1, null);

        var result = await f.HandleAsync<QuoteCreatedEmailHandler>(message);

        result.Outcome.Should().Be(MessageOutcome.DeadLetter);
        result.Reason.Should().Be(DeadLetterReasons.QuoteNotFound);
    }

    [Theory]
    [InlineData("invalid-json")]
    [InlineData("bad-quote-id")]
    [InlineData("unknown-type")]
    public async Task PoisonMessage_IsDeadLetteredByBothHandlers_AndWritesNothing(string kind)
    {
        var email = new CapturingEmailSender();
        await using var f = new SqliteMessagingFixture(email);
        var poison = MessagingDevEndpoints.CreatePoison(kind, SqliteMessagingFixture.Start)!;
        var message = new InboundMessage(poison.MessageId, poison.Subject, poison.Body, 1, null);

        (await f.HandleAsync<QuoteCreatedAuditHandler>(message)).Outcome.Should().Be(MessageOutcome.DeadLetter);
        (await f.HandleAsync<QuoteCreatedEmailHandler>(message)).Outcome.Should().Be(MessageOutcome.DeadLetter);

        email.Messages.Should().BeEmpty();
        (await f.WithDbAsync(db => db.AuditLogs.CountAsync())).Should().Be(0);
        (await f.WithDbAsync(db => db.ProcessedMessages.CountAsync())).Should().Be(0);
    }
}
