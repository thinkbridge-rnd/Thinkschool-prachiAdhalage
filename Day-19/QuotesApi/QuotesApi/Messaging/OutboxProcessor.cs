using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuotesApi.Common;
using QuotesApi.Configuration;
using QuotesApi.Data;
using QuotesApi.Diagnostics;

namespace QuotesApi.Messaging;

/// <summary>
/// One pass over the outbox (Day 18's QuoteNotificationProcessor,
/// generalised): claim the rows that are due, publish each, record the
/// result. Scoped (uses the scoped DbContext); the publisher worker creates a
/// new scope for every pass.
///
/// Claiming: a conditional UPDATE moves a row from Pending to Processing with
/// a lock time; only one caller can win it, so two API instances never
/// publish the same row at the same time. A row left in Processing by a
/// crashed instance is taken again once its lock expires.
///
/// At least once: a crash after the broker accepted the message but before
/// Published is saved publishes it again later. Duplicate detection on the
/// topic (same MessageId) and the consumers' dedupe make that harmless.
/// </summary>
public sealed class OutboxProcessor
{
    private readonly QuotesDbContext _db;
    private readonly IEventPublisher _publisher;
    private readonly IClock _clock;
    private readonly OutboxOptions _options;
    private readonly ILogger<OutboxProcessor> _logger;

    public OutboxProcessor(
        QuotesDbContext db,
        IEventPublisher publisher,
        IClock clock,
        IOptions<OutboxOptions> options,
        ILogger<OutboxProcessor> logger)
    {
        _db = db;
        _publisher = publisher;
        _clock = clock;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>
    /// Publishes up to BatchSize due rows and returns how many it handled.
    /// stoppingToken (host shutdown) stops it from claiming the next row; a
    /// publish already in progress is not cancelled by it.
    /// </summary>
    public async Task<int> ProcessDueAsync(CancellationToken stoppingToken)
    {
        var now = _clock.UtcNow.UtcDateTime;

        var dueIds = await _db.OutboxMessages
            .AsNoTracking()
            .Where(m =>
                (m.Status == OutboxMessageStatus.Pending && m.NextAttemptAt <= now) ||
                (m.Status == OutboxMessageStatus.Processing && m.LockedUntil <= now))
            .OrderBy(m => m.CreatedAt)
            .Select(m => m.Id)
            .Take(_options.BatchSize)
            .ToListAsync(stoppingToken);

        var handled = 0;

        foreach (var id in dueIds)
        {
            // Graceful shutdown: finish the current row, never start a new one.
            if (stoppingToken.IsCancellationRequested)
                break;

            if (!await TryClaimAsync(id, stoppingToken))
                continue; // another publisher took it

            await PublishClaimedAsync(id);
            handled++;
        }

        return handled;
    }

    private async Task<bool> TryClaimAsync(Guid id, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow.UtcDateTime;
        var lockedUntil = now + _options.LockDuration;

        var claimed = await _db.OutboxMessages
            .Where(m => m.Id == id &&
                ((m.Status == OutboxMessageStatus.Pending && m.NextAttemptAt <= now) ||
                 (m.Status == OutboxMessageStatus.Processing && m.LockedUntil <= now)))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(m => m.Status, OutboxMessageStatus.Processing)
                .SetProperty(m => m.LockedUntil, lockedUntil),
                cancellationToken);

        return claimed == 1;
    }

    // No stoppingToken on purpose: once claimed, the publish runs to the end
    // (bounded by PublishTimeout) and its result is saved even if shutdown
    // starts meanwhile, so we always know whether it was published.
    private async Task PublishClaimedAsync(Guid id)
    {
        var message = await _db.OutboxMessages.SingleAsync(m => m.Id == id);
        var attempt = message.Attempts + 1;

        using var activity = QuotesTelemetry.ActivitySource.StartActivity(QuotesTelemetry.Spans.OutboxPublish);
        activity?.SetTag(QuotesTelemetry.Tags.MessageId, message.Id.ToString());
        activity?.SetTag(QuotesTelemetry.Tags.MessageType, message.Type);
        activity?.SetTag(QuotesTelemetry.Tags.OutboxAttempt, attempt);

        var started = Stopwatch.GetTimestamp();
        using var publishTimeout = new CancellationTokenSource(_options.PublishTimeout);

        try
        {
            await _publisher.PublishAsync(message, publishTimeout.Token);

            message.MarkPublished(_clock.UtcNow);
            await _db.SaveChangesAsync(CancellationToken.None);

            activity?.SetTag(QuotesTelemetry.Tags.OutboxOutcome, "published");
            _logger.LogInformation(
                "Outbox message {MessageId} ({Type}) published on attempt {Attempt} in {ElapsedMs} ms",
                message.Id, message.Type, attempt, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
        catch (Exception ex)
        {
            QuotesTelemetry.RecordFailure(activity, ex);

            var error = ex is OperationCanceledException && publishTimeout.IsCancellationRequested
                ? $"Timed out after {_options.PublishTimeout} (sign-in to the broker or the publish took too long)"
                : $"{ex.GetType().Name}: {ex.Message}";

            message.RecordFailure(error, _clock.UtcNow, _options.MaxAttempts, _options.RetryBaseDelay);
            await _db.SaveChangesAsync(CancellationToken.None);

            if (message.Status == OutboxMessageStatus.Failed)
            {
                activity?.SetTag(QuotesTelemetry.Tags.OutboxOutcome, "failed");
                _logger.LogError(ex,
                    "Outbox message {MessageId} ({Type}) failed on attempt {Attempt} ({Error}); giving up after {MaxAttempts} attempts",
                    message.Id, message.Type, attempt, error, _options.MaxAttempts);
            }
            else
            {
                activity?.SetTag(QuotesTelemetry.Tags.OutboxOutcome, "retry");
                _logger.LogWarning(ex,
                    "Outbox message {MessageId} ({Type}) failed on attempt {Attempt} ({Error}); retrying at {NextAttemptAt:o}",
                    message.Id, message.Type, attempt, error, message.NextAttemptAt);
            }
        }
    }
}
