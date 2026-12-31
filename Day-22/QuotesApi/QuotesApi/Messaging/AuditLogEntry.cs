namespace QuotesApi.Messaging;

/// <summary>
/// Day 19: one row per QuoteCreated event received on the "audit-log"
/// subscription. Written in the same transaction as its ProcessedMessages row,
/// so a redelivered message can never add a second audit row.
/// </summary>
public class AuditLogEntry
{
    public const int MaxEventTypeLength = 100;
    public const int MaxOwnerIdLength = 200;

    public int Id { get; private set; }

    public string MessageId { get; private set; } = string.Empty;

    public string EventType { get; private set; } = string.Empty;

    public int QuoteId { get; private set; }

    public string OwnerId { get; private set; } = string.Empty;

    /// <summary>The event body as received.</summary>
    public string Payload { get; private set; } = string.Empty;

    public string? CorrelationId { get; private set; }

    /// <summary>When Service Bus accepted the message (null in memory).</summary>
    public DateTime? EnqueuedAt { get; private set; }

    public DateTime RecordedAt { get; private set; }

    /// <summary>Instance that handled it (competing consumers).</summary>
    public string? HandledBy { get; private set; }

    private AuditLogEntry() { }

    public static AuditLogEntry From(
        InboundMessage message,
        QuoteCreatedV1 @event,
        DateTimeOffset recordedAt,
        string? handledBy) => new()
    {
        MessageId = message.MessageId.Length <= ProcessedMessage.MaxMessageIdLength
            ? message.MessageId
            : message.MessageId[..ProcessedMessage.MaxMessageIdLength],
        EventType = MessageTypes.QuoteCreated,
        QuoteId = @event.QuoteId,
        OwnerId = @event.OwnerId.Length <= MaxOwnerIdLength ? @event.OwnerId : @event.OwnerId[..MaxOwnerIdLength],
        Payload = message.Body.ToString(),
        CorrelationId = message.CorrelationId is { Length: > OutboxMessage.MaxCorrelationIdLength }
            ? message.CorrelationId[..OutboxMessage.MaxCorrelationIdLength]
            : message.CorrelationId,
        EnqueuedAt = message.EnqueuedAt?.UtcDateTime,
        RecordedAt = recordedAt.UtcDateTime,
        HandledBy = handledBy is { Length: > ProcessedMessage.MaxHandledByLength }
            ? handledBy[..ProcessedMessage.MaxHandledByLength]
            : handledBy
    };
}
