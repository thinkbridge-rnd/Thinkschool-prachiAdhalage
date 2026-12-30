using QuotesApi.Models;

namespace QuotesApi.Messaging;

public enum OutboxMessageStatus
{
    /// <summary>Waiting to be published (first try, or a retry after a failure).</summary>
    Pending,
    /// <summary>Claimed by a publisher; LockedUntil says when the claim expires.</summary>
    Processing,
    /// <summary>Accepted by the broker (Service Bus) or handled in memory.</summary>
    Published,
    /// <summary>Gave up after MaxAttempts failures.</summary>
    Failed
}

/// <summary>
/// Day 19 transactional outbox row: "publish this event".
/// Day 18 had a QuoteNotification row ("send this email to this address").
/// Generalised: the row no longer says what to do (email), only what
/// happened (Type + Payload). Who reacts is up to the topic's subscriptions
/// (email, audit, ...), and the email consumer looks up the recipient itself.
///
/// Saved in the same database transaction as the quote, so a quote is never
/// saved without its event and no event is published for a rolled-back quote.
/// Id is the Service Bus MessageId: the same on every publish retry, which is
/// what both duplicate detection and the consumers' dedupe key on.
/// </summary>
public class OutboxMessage
{
    public const int MaxTypeLength = 100;
    public const int MaxCorrelationIdLength = 100;
    public const int MaxErrorLength = 1000;

    public Guid Id { get; private set; }

    /// <summary>Event type, sent as the Service Bus Subject (e.g. QuoteCreated).</summary>
    public string Type { get; private set; } = string.Empty;

    /// <summary>The event as JSON, sent as the message body.</summary>
    public string Payload { get; private set; } = string.Empty;

    /// <summary>Trace id of the request that created the event; ties the logs together.</summary>
    public string? CorrelationId { get; private set; }

    public OutboxMessageStatus Status { get; private set; }

    public int Attempts { get; private set; }

    public DateTime CreatedAt { get; private set; }

    /// <summary>A Pending row is not picked up before this time (retry backoff).</summary>
    public DateTime NextAttemptAt { get; private set; }

    /// <summary>A Processing row whose claim expired (publisher crashed) is picked up again.</summary>
    public DateTime? LockedUntil { get; private set; }

    public DateTime? PublishedAt { get; private set; }

    public string? LastError { get; private set; }

    /// <summary>
    /// Day 20: the quote this event is about (EF Core relationship
    /// OutboxMessage *..1 Quote, optional). Null for events that are not about
    /// a quote and for Day 19 rows written before the column existed (the
    /// migration back-fills those it can match). The foreign key means the
    /// database itself refuses an event for a quote that does not exist.
    /// </summary>
    public int? QuoteId { get; private set; }

    /// <summary>Navigation to <see cref="QuoteId"/>; loaded only with Include.</summary>
    public Quote? Quote { get; private set; }

    private OutboxMessage() { }

    public static OutboxMessage Create(
        string type,
        string payload,
        DateTimeOffset now,
        string? correlationId = null,
        Guid? id = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentException.ThrowIfNullOrWhiteSpace(payload);

        return new OutboxMessage
        {
            Id = id ?? Guid.NewGuid(),
            Type = type,
            Payload = payload,
            CorrelationId = correlationId is { Length: > MaxCorrelationIdLength }
                ? correlationId[..MaxCorrelationIdLength]
                : correlationId,
            Status = OutboxMessageStatus.Pending,
            CreatedAt = now.UtcDateTime,
            NextAttemptAt = now.UtcDateTime
        };
    }

    /// <summary>
    /// The QuoteCreated event for a quote that has just been inserted (its Id
    /// is known). EventId and the row Id are the same Guid.
    /// </summary>
    public static OutboxMessage ForQuoteCreated(Quote quote, DateTimeOffset now, string? correlationId)
    {
        ArgumentNullException.ThrowIfNull(quote);
        if (quote.Id <= 0)
            throw new InvalidOperationException("The quote must be saved (have an Id) before its event is created.");

        var id = Guid.NewGuid();
        var @event = new QuoteCreatedV1(
            id,
            quote.Id,
            quote.OwnerId,
            quote.Author,
            quote.Text,
            new DateTimeOffset(DateTime.SpecifyKind(quote.CreatedAt ?? now.UtcDateTime, DateTimeKind.Utc)));

        var message = Create(MessageTypes.QuoteCreated, MessageJson.Serialize(@event), now, correlationId, id);
        message.QuoteId = quote.Id; // Day 20: foreign key to Quotes
        return message;
    }

    public void MarkPublished(DateTimeOffset now)
    {
        Attempts++;
        Status = OutboxMessageStatus.Published;
        PublishedAt = now.UtcDateTime;
        LockedUntil = null;
        LastError = null;
    }

    /// <summary>
    /// Records a failed attempt: back to Pending with exponential backoff
    /// (retryBaseDelay * 2^(attempt-1)), or Failed once maxAttempts is reached.
    /// </summary>
    public void RecordFailure(string error, DateTimeOffset now, int maxAttempts, TimeSpan retryBaseDelay)
    {
        Attempts++;
        LockedUntil = null;
        LastError = error.Length <= MaxErrorLength ? error : error[..MaxErrorLength];

        if (Attempts >= maxAttempts)
        {
            Status = OutboxMessageStatus.Failed;
            return;
        }

        Status = OutboxMessageStatus.Pending;
        NextAttemptAt = now.UtcDateTime + retryBaseDelay * Math.Pow(2, Attempts - 1);
    }
}
