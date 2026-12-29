using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuotesApi.Common;
using QuotesApi.Configuration;
using QuotesApi.Data;

namespace QuotesApi.Messaging;

/// <summary>
/// Day 19 consumer 2 ("audit-log" subscription): records every QuoteCreated
/// event in the AuditLogs table.
///
/// Idempotency (dedupe on MessageId), fully safe here: the AuditLogs row and
/// the ProcessedMessages row are inserted by ONE SaveChanges, i.e. one
/// database transaction. A second delivery of the same MessageId either sees
/// the ProcessedMessages row and stops, or (two deliveries at the same time)
/// hits the primary key and the whole insert rolls back. Either way exactly
/// one audit row: duplicates are delivered, but have no effect.
/// </summary>
public sealed class QuoteCreatedAuditHandler : IMessageHandler
{
    public const string Name = "audit-log";

    private readonly QuotesDbContext _db;
    private readonly ProcessedMessageStore _processed;
    private readonly IClock _clock;
    private readonly string _instance;
    private readonly ILogger<QuoteCreatedAuditHandler> _logger;

    public QuoteCreatedAuditHandler(
        QuotesDbContext db,
        ProcessedMessageStore processed,
        IClock clock,
        IOptions<MessagingOptions> messaging,
        ILogger<QuoteCreatedAuditHandler> logger)
    {
        _db = db;
        _processed = processed;
        _clock = clock;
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

        var now = _clock.UtcNow;
        var processed = _db.ProcessedMessages.Add(new ProcessedMessage(message.MessageId, Name, now, _instance));
        var audit = _db.AuditLogs.Add(AuditLogEntry.From(message, @event, now, _instance));

        try
        {
            await _db.SaveChangesAsync(cancellationToken); // both rows or neither
        }
        catch (DbUpdateException)
        {
            processed.State = EntityState.Detached;
            audit.State = EntityState.Detached;

            // Lost a race with another delivery of the same message: the
            // primary key rejected our insert and nothing was written.
            if (await _processed.ExistsAsync(message.MessageId, Name, CancellationToken.None))
                return HandleResult.Duplicate();
            throw;
        }

        _logger.LogInformation(
            "Audit log {AuditLogId} written for quote {QuoteId} (message {MessageId})",
            audit.Entity.Id, @event.QuoteId, message.MessageId);

        return HandleResult.Completed($"Audit log {audit.Entity.Id} written");
    }
}
