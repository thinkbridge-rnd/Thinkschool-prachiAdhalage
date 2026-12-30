namespace QuotesApi.Messaging;

/// <summary>
/// A received message, independent of Service Bus, so handlers can be unit
/// tested and reused by the in-memory transport.
/// </summary>
public sealed record InboundMessage(
    string MessageId,
    string? Subject,
    BinaryData Body,
    int DeliveryCount,
    string? CorrelationId,
    DateTimeOffset? EnqueuedAt = null);

public enum MessageOutcome
{
    /// <summary>Handled: complete it (removed from the subscription).</summary>
    Completed,
    /// <summary>Already handled before (same MessageId): complete it, change nothing.</summary>
    Duplicate,
    /// <summary>Temporary failure: abandon it so Service Bus delivers it again.</summary>
    Retry,
    /// <summary>Will never succeed (poison): move it to the dead-letter queue now.</summary>
    DeadLetter
}

public sealed record HandleResult(MessageOutcome Outcome, string? Reason = null, string? Description = null)
{
    public static HandleResult Completed(string? description = null) => new(MessageOutcome.Completed, null, description);

    public static HandleResult Duplicate() => new(MessageOutcome.Duplicate, null, "MessageId already processed");

    public static HandleResult Retry(string description) => new(MessageOutcome.Retry, null, description);

    public static HandleResult DeadLetter(string reason, string description) => new(MessageOutcome.DeadLetter, reason, description);
}

/// <summary>Dead-letter reasons we set ourselves (Service Bus adds MaxDeliveryCountExceeded).</summary>
public static class DeadLetterReasons
{
    public const string UnsupportedMessageType = "UnsupportedMessageType";
    public const string InvalidPayload = "InvalidPayload";
    public const string QuoteNotFound = "QuoteNotFound";
}

/// <summary>
/// One consumer of the topic (one subscription). Returns what to do with the
/// message; throwing means "temporary failure", i.e. Retry.
/// </summary>
public interface IMessageHandler
{
    /// <summary>Key in ProcessedMessages; also the subscription it reads by default.</summary>
    string ConsumerName { get; }

    Task<HandleResult> HandleAsync(InboundMessage message, CancellationToken cancellationToken);
}
