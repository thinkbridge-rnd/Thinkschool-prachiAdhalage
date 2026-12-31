using Microsoft.EntityFrameworkCore;
using QuotesApi.Data;

namespace QuotesApi.Messaging;

/// <summary>
/// Day 19 idempotency key: "consumer X has handled MessageId Y".
/// Primary key (MessageId, Consumer): the same message can be recorded once
/// per consumer (email and audit each get their own copy), never twice by
/// the same consumer. Service Bus delivers at least once, so a consumer
/// checks this table before doing its work.
/// </summary>
public class ProcessedMessage
{
    public const int MaxMessageIdLength = 128; // Service Bus MessageId limit
    public const int MaxConsumerLength = 100;
    public const int MaxHandledByLength = 200;

    public string MessageId { get; private set; } = string.Empty;

    public string Consumer { get; private set; } = string.Empty;

    public DateTime ProcessedAt { get; private set; }

    /// <summary>Instance that handled it (competing consumers).</summary>
    public string? HandledBy { get; private set; }

    private ProcessedMessage() { }

    public ProcessedMessage(string messageId, string consumer, DateTimeOffset processedAt, string? handledBy)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(consumer);

        MessageId = messageId.Length <= MaxMessageIdLength ? messageId : messageId[..MaxMessageIdLength];
        Consumer = consumer;
        ProcessedAt = processedAt.UtcDateTime;
        HandledBy = handledBy is { Length: > MaxHandledByLength } ? handledBy[..MaxHandledByLength] : handledBy;
    }
}

/// <summary>Reads and writes ProcessedMessages for one consumer.</summary>
public sealed class ProcessedMessageStore
{
    private readonly QuotesDbContext _db;

    public ProcessedMessageStore(QuotesDbContext db) => _db = db;

    public Task<bool> ExistsAsync(string messageId, string consumer, CancellationToken cancellationToken) =>
        _db.ProcessedMessages.AsNoTracking()
            .AnyAsync(p => p.MessageId == messageId && p.Consumer == consumer, cancellationToken);

    /// <summary>
    /// Records the message as handled. Returns false when it was already
    /// recorded (the primary key rejected the insert): another delivery of the
    /// same message got there first.
    /// </summary>
    public async Task<bool> TryAddAsync(ProcessedMessage processed, CancellationToken cancellationToken)
    {
        var entry = _db.ProcessedMessages.Add(processed);
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException)
        {
            entry.State = EntityState.Detached;
            if (await ExistsAsync(processed.MessageId, processed.Consumer, CancellationToken.None))
                return false;
            throw;
        }
    }
}
