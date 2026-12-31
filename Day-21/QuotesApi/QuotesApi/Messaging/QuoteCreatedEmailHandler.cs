using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuotesApi.Common;
using QuotesApi.Configuration;
using QuotesApi.Data;
using QuotesApi.Notifications;

namespace QuotesApi.Messaging;

/// <summary>
/// Day 19 consumer 1 ("email-notifications" subscription): emails the quote's
/// owner. The Day 18 email code (owner lookup, email builder, ACS sender) is
/// reused; only the trigger changed from an outbox row to a QuoteCreated event.
///
/// Idempotency (dedupe on MessageId):
///   1. already in ProcessedMessages for this consumer? -> Duplicate, no email;
///   2. send the email;
///   3. record (MessageId, "email-notifications") in ProcessedMessages.
/// An email cannot join a database transaction, so a crash between 2 and 3
/// sends it again on redelivery: at least once, the same trade-off as Day 18.
/// </summary>
public sealed class QuoteCreatedEmailHandler : IMessageHandler
{
    public const string Name = "email-notifications";

    private readonly QuotesDbContext _db;
    private readonly ProcessedMessageStore _processed;
    private readonly IOwnerEmailResolver _ownerEmails;
    private readonly QuoteNotificationEmailFactory _emailFactory;
    private readonly IEmailSender _sender;
    private readonly IClock _clock;
    private readonly EmailOptions _email;
    private readonly string _instance;
    private readonly ILogger<QuoteCreatedEmailHandler> _logger;

    public QuoteCreatedEmailHandler(
        QuotesDbContext db,
        ProcessedMessageStore processed,
        IOwnerEmailResolver ownerEmails,
        QuoteNotificationEmailFactory emailFactory,
        IEmailSender sender,
        IClock clock,
        IOptions<EmailOptions> email,
        IOptions<MessagingOptions> messaging,
        ILogger<QuoteCreatedEmailHandler> logger)
    {
        _db = db;
        _processed = processed;
        _ownerEmails = ownerEmails;
        _emailFactory = emailFactory;
        _sender = sender;
        _clock = clock;
        _email = email.Value;
        _instance = messaging.Value.ResolveInstanceName();
        _logger = logger;
    }

    public string ConsumerName => Name;

    public async Task<HandleResult> HandleAsync(InboundMessage message, CancellationToken cancellationToken)
    {
        if (!QuoteCreatedReader.TryRead(message, out var @event, out var deadLetter))
            return deadLetter;

        if (await _processed.ExistsAsync(message.MessageId, Name, cancellationToken))
            return HandleResult.Duplicate();

        if (!_email.Enabled)
        {
            await _processed.TryAddAsync(new ProcessedMessage(message.MessageId, Name, _clock.UtcNow, _instance), cancellationToken);
            return HandleResult.Completed("Email disabled; nothing sent");
        }

        // Soft-deleted quotes still count (IgnoreQueryFilters): the quote was
        // added, so the owner still gets the "added" email, as on Day 18.
        // A quote id that never existed is poison.
        var quoteExists = await _db.Quotes
            .IgnoreQueryFilters()
            .AnyAsync(q => q.Id == @event.QuoteId, cancellationToken);

        if (!quoteExists)
            return HandleResult.DeadLetter(DeadLetterReasons.QuoteNotFound, $"Quote {@event.QuoteId} does not exist.");

        var recipient = await _ownerEmails.ResolveAsync(@event.OwnerId, cancellationToken);
        if (recipient is null)
        {
            // Entra owner (no local Users row): nothing to send, not an error.
            await _processed.TryAddAsync(new ProcessedMessage(message.MessageId, Name, _clock.UtcNow, _instance), cancellationToken);
            return HandleResult.Completed($"No local email for owner {@event.OwnerId}; nothing sent");
        }

        var email = _emailFactory.Create(recipient, @event);
        var started = Stopwatch.GetTimestamp();

        // Own timeout, not the caller's token: once the send has started it
        // finishes (or times out) even if the host starts shutting down, so we
        // know whether the email went out and can record it.
        using var sendTimeout = new CancellationTokenSource(_email.SendTimeout);
        var result = await _sender.SendAsync(email, sendTimeout.Token); // throws -> Retry

        await _processed.TryAddAsync(
            new ProcessedMessage(message.MessageId, Name, _clock.UtcNow, _instance),
            CancellationToken.None);

        _logger.LogInformation(
            "Email for quote {QuoteId} sent to {Recipient} in {ElapsedMs} ms (message {MessageId}, provider id {ProviderMessageId})",
            @event.QuoteId,
            EmailAddressMask.Mask(recipient),
            (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            message.MessageId,
            result.ProviderMessageId);

        return HandleResult.Completed($"Email sent (provider id {result.ProviderMessageId})");
    }
}
