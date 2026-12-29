using FluentAssertions;
using Microsoft.Extensions.Options;
using QuotesApi.Configuration;
using QuotesApi.Messaging;
using QuotesApi.Models;
using QuotesApi.Notifications;

namespace Quotes.Tests.Unit.Messaging;

/// <summary>Day 19: outbox row, event contract, poison detection, Service Bus mapping.</summary>
public class MessagingModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 10, 0, 0, TimeSpan.Zero);

    private static OutboxMessage NewRow() => OutboxMessage.Create(MessageTypes.QuoteCreated, "{}", Now, "trace-1");

    private static QuoteCreatedV1 NewEvent(string author = "Author", string text = "Text") =>
        new(Guid.NewGuid(), 42, "1", author, text, Now);

    private static InboundMessage Message(string? subject, string body) =>
        new(Guid.NewGuid().ToString(), subject, BinaryData.FromString(body), 1, null);

    [Fact]
    public void Create_IsPendingAndDueImmediately_WithANewGuid()
    {
        var row = NewRow();

        row.Id.Should().NotBeEmpty();
        row.Status.Should().Be(OutboxMessageStatus.Pending);
        row.Attempts.Should().Be(0);
        row.NextAttemptAt.Should().Be(Now.UtcDateTime);
        row.CorrelationId.Should().Be("trace-1");
    }

    [Fact]
    public void ForQuoteCreated_RejectsAQuoteThatIsNotSavedYet()
    {
        var unsaved = Quote.Create("Author", "Text", "1", Now).Value!;

        var act = () => OutboxMessage.ForQuoteCreated(unsaved, Now, null);

        act.Should().Throw<InvalidOperationException>().WithMessage("*saved*");
    }

    [Fact]
    public void RecordFailure_BacksOffExponentially_ThenFails()
    {
        var row = NewRow();
        var baseDelay = TimeSpan.FromSeconds(30);

        row.RecordFailure("boom", Now, maxAttempts: 3, baseDelay);
        row.Status.Should().Be(OutboxMessageStatus.Pending);
        row.NextAttemptAt.Should().Be(Now.UtcDateTime + TimeSpan.FromSeconds(30));

        row.RecordFailure("boom", Now, maxAttempts: 3, baseDelay);
        row.NextAttemptAt.Should().Be(Now.UtcDateTime + TimeSpan.FromSeconds(60));

        row.RecordFailure("boom", Now, maxAttempts: 3, baseDelay);
        row.Status.Should().Be(OutboxMessageStatus.Failed);
        row.Attempts.Should().Be(3);
    }

    [Fact]
    public void RecordFailure_TruncatesLongErrors()
    {
        var row = NewRow();

        row.RecordFailure(new string('x', 5000), Now, 5, TimeSpan.FromSeconds(1));

        row.LastError!.Length.Should().Be(OutboxMessage.MaxErrorLength);
    }

    [Fact]
    public void MarkPublished_ClearsErrorAndLock()
    {
        var row = NewRow();
        row.RecordFailure("boom", Now, 5, TimeSpan.FromSeconds(1));

        row.MarkPublished(Now.AddMinutes(1));

        row.Status.Should().Be(OutboxMessageStatus.Published);
        row.Attempts.Should().Be(2);
        row.PublishedAt.Should().Be(Now.AddMinutes(1).UtcDateTime);
        row.LastError.Should().BeNull();
        row.LockedUntil.Should().BeNull();
    }

    [Fact]
    public void Reader_ReadsAValidEvent()
    {
        var @event = NewEvent();

        var ok = QuoteCreatedReader.TryRead(
            Message(MessageTypes.QuoteCreated, MessageJson.Serialize(@event)), out var read, out _);

        ok.Should().BeTrue();
        read.Should().Be(@event);
    }

    [Theory]
    [InlineData("QuoteCreated", "{ not json", DeadLetterReasons.InvalidPayload)]
    [InlineData("QuoteCreated", "", DeadLetterReasons.InvalidPayload)]
    [InlineData("QuoteCreated", "null", DeadLetterReasons.InvalidPayload)]
    [InlineData("QuoteCreated", "{\"quoteId\":\"abc\",\"ownerId\":\"1\",\"author\":\"a\",\"text\":\"t\"}", DeadLetterReasons.InvalidPayload)]
    [InlineData("QuoteCreated", "{\"quoteId\":0,\"ownerId\":\"1\",\"author\":\"a\",\"text\":\"t\"}", DeadLetterReasons.InvalidPayload)]
    [InlineData("QuoteCreated", "{\"quoteId\":5,\"author\":\"a\",\"text\":\"t\"}", DeadLetterReasons.InvalidPayload)]
    [InlineData("QuoteRenamed", "{\"quoteId\":5,\"ownerId\":\"1\",\"author\":\"a\",\"text\":\"t\"}", DeadLetterReasons.UnsupportedMessageType)]
    [InlineData(null, "{}", DeadLetterReasons.UnsupportedMessageType)]
    public void Reader_FlagsPoisonMessages(string? subject, string body, string reason)
    {
        var ok = QuoteCreatedReader.TryRead(Message(subject, body), out _, out var deadLetter);

        ok.Should().BeFalse();
        deadLetter.Outcome.Should().Be(MessageOutcome.DeadLetter);
        deadLetter.Reason.Should().Be(reason);
        deadLetter.Description.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void ServiceBusMessage_UsesTheOutboxIdAsMessageId()
    {
        var row = NewRow();

        var message = ServiceBusEventPublisher.ToServiceBusMessage(row);

        message.MessageId.Should().Be(row.Id.ToString(), "the same id on every retry: duplicate detection and dedupe key on it");
        message.Subject.Should().Be(MessageTypes.QuoteCreated);
        message.CorrelationId.Should().Be("trace-1");
        message.ContentType.Should().Be("application/json");
        message.Body.ToString().Should().Be("{}");
    }

    [Theory]
    [InlineData("invalid-json")]
    [InlineData("bad-quote-id")]
    [InlineData("unknown-type")]
    public void PoisonKinds_AreRejectedByTheReader(string kind)
    {
        var poison = MessagingDevEndpoints.CreatePoison(kind, Now)!;

        var ok = QuoteCreatedReader.TryRead(
            new InboundMessage(poison.MessageId, poison.Subject, poison.Body, 1, null), out _, out _);

        ok.Should().BeFalse();
    }

    [Fact]
    public void PoisonKinds_AlwaysFails_CarriesTheSimulateFlag_UnknownKindIsNull()
    {
        var poison = MessagingDevEndpoints.CreatePoison("always-fails", Now)!;

        poison.ApplicationProperties[ServiceBusConsumerWorker<QuoteCreatedEmailHandler>.SimulateFailureProperty]
            .Should().Be(true);
        MessagingDevEndpoints.CreatePoison("nope", Now).Should().BeNull();
    }

    [Theory]
    [InlineData("prachi@gmail.com", "p***@gmail.com")]
    [InlineData("a@b.c", "a***@b.c")]
    [InlineData("not-an-email", "***")]
    [InlineData("", "(none)")]
    [InlineData(null, "(none)")]
    public void EmailAddressMask_HidesTheLocalPart(string? input, string expected) =>
        EmailAddressMask.Mask(input).Should().Be(expected);

    [Fact]
    public void EmailFactory_BuildsFromTheEvent_AndHtmlEncodesUserText()
    {
        var factory = new QuoteNotificationEmailFactory(Options.Create(new EmailOptions()));

        var email = factory.Create(" owner@example.com ", NewEvent("<b>Eve</b>", "<script>alert(1)</script> & more"));

        email.To.Should().Be("owner@example.com");
        email.Subject.Should().Be("New quote added (#42)");
        email.HtmlBody.Should().NotContain("<script>").And.NotContain("<b>Eve</b>");
        email.HtmlBody.Should().Contain("&lt;script&gt;alert(1)&lt;/script&gt; &amp; more");
        email.PlainTextBody.Should().Contain("<script>alert(1)</script>", "plain text is never rendered as HTML");
    }

    [Fact]
    public void EmailFactory_AddsLinkOnlyWhenAppBaseUrlIsSet()
    {
        new QuoteNotificationEmailFactory(Options.Create(new EmailOptions()))
            .Create("o@example.com", NewEvent()).HtmlBody.Should().NotContain("<a ");

        new QuoteNotificationEmailFactory(Options.Create(new EmailOptions { AppBaseUrl = "https://quotes.example.com/" }))
            .Create("o@example.com", NewEvent()).HtmlBody.Should().Contain("href=\"https://quotes.example.com/quotes/42\"");
    }

    [Fact]
    public async Task Signal_CollapsesManyNotifiesIntoOneWakeUp()
    {
        var signal = new OutboxSignal();

        signal.Notify();
        signal.Notify();
        signal.Notify();

        (await signal.WaitAsync(CancellationToken.None)).Should().BeTrue();

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        var second = async () => await signal.WaitAsync(cts.Token);
        await second.Should().ThrowAsync<OperationCanceledException>("only one wake-up was buffered");
    }

    [Fact]
    public void InstanceName_DefaultsToMachineAndProcess()
    {
        new MessagingOptions().ResolveInstanceName().Should().Be($"{Environment.MachineName}-{Environment.ProcessId}");
        new MessagingOptions { InstanceName = "api-2" }.ResolveInstanceName().Should().Be("api-2");
    }
}
