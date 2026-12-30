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
///
/// Day 20 changes:
///   * the publish and the "mark sent" are separate steps, and a fault hook
///     (IOutboxFaultInjector) sits before and after the publish, so the crash
///     windows can be tested: whatever the hook throws escapes the pass with
///     nothing saved, like a process that died; the row stays Processing
///     until its lock expires and is then published again;
///   * "mark sent" / "record failure" are optimistic-concurrency updates on
///     LockedUntil: a relay that lost its claim (lock expired, another relay
///     took the row over) cannot overwrite the other relay's result.
/// </summary>
public sealed class OutboxProcessor
{
    private readonly QuotesDbContext _db;
    private readonly IEventPublisher _publisher;
    private readonly IClock _clock;
    private readonly OutboxOptions _options;
    private readonly ILogger<OutboxProcessor> _logger;
    private readonly IOutboxFaultInjector _faults;

    public OutboxProcessor(
        QuotesDbContext db,
        IEventPublisher publisher,
        IClock clock,
        IOptions<OutboxOptions> options,
        ILogger<OutboxProcessor> logger,
        IOutboxFaultInjector? faults = null)
    {
        _db = db;
        _publisher = publisher;
        _clock = clock;
        _options = options.Value;
        _logger = logger;
        _faults = faults ?? NoOutboxFaults.Instance;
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
        // Loaded AFTER the claim, so LockedUntil (the concurrency token) is
        // the lock this relay holds.
        var message = await _db.OutboxMessages.SingleAsync(m => m.Id == id);
        var attempt = message.Attempts + 1;

        using var activity = QuotesTelemetry.ActivitySource.StartActivity(QuotesTelemetry.Spans.OutboxPublish);
        activity?.SetTag(QuotesTelemetry.Tags.MessageId, message.Id.ToString());
        activity?.SetTag(QuotesTelemetry.Tags.MessageType, message.Type);
        activity?.SetTag(QuotesTelemetry.Tags.OutboxAttempt, attempt);

        var started = Stopwatch.GetTimestamp();

        // Crash window 1: claimed, nothing sent yet.
        _faults.BeforePublish(message);

        // Step 1: publish. Only a failure of the publish itself is a "failed
        // attempt" (backoff, retry); anything after it is not.
        Exception? publishError = null;
        using (var publishTimeout = new CancellationTokenSource(_options.PublishTimeout))
        {
            try
            {
                await _publisher.PublishAsync(message, publishTimeout.Token);
            }
            catch (Exception ex)
            {
                publishError = ex is OperationCanceledException && publishTimeout.IsCancellationRequested
                    ? new TimeoutException(
                        $"Timed out after {_options.PublishTimeout} (sign-in to the broker or the publish took too long)", ex)
                    : ex;
            }
        }

        if (publishError is null)
        {
            // Crash window 2: the broker HAS the message, the database still
            // says Processing. A crash here (or the database going away on the
            // save below) leaves the row Processing; once the lock expires it
            // is published again with the same MessageId (at least once).
            _faults.AfterPublish(message);

            // Step 2: mark sent.
            message.MarkPublished(_clock.UtcNow);
            if (!await TrySaveOwnedAsync(message, activity))
                return;

            activity?.SetTag(QuotesTelemetry.Tags.OutboxOutcome, "published");
            _logger.LogInformation(
                "Outbox message {MessageId} ({Type}) published on attempt {Attempt} in {ElapsedMs} ms",
                message.Id, message.Type, attempt, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            return;
        }

        QuotesTelemetry.RecordFailure(activity, publishError);

        var error = publishError is TimeoutException
            ? publishError.Message
            : $"{publishError.GetType().Name}: {publishError.Message}";

        message.RecordFailure(error, _clock.UtcNow, _options.MaxAttempts, _options.RetryBaseDelay);
        if (!await TrySaveOwnedAsync(message, activity))
            return;

        if (message.Status == OutboxMessageStatus.Failed)
        {
            activity?.SetTag(QuotesTelemetry.Tags.OutboxOutcome, "failed");
            _logger.LogError(publishError,
                "Outbox message {MessageId} ({Type}) failed on attempt {Attempt} ({Error}); giving up after {MaxAttempts} attempts",
                message.Id, message.Type, attempt, error, _options.MaxAttempts);
        }
        else
        {
            activity?.SetTag(QuotesTelemetry.Tags.OutboxOutcome, "retry");
            _logger.LogWarning(publishError,
                "Outbox message {MessageId} ({Type}) failed on attempt {Attempt} ({Error}); retrying at {NextAttemptAt:o}",
                message.Id, message.Type, attempt, error, message.NextAttemptAt);
        }
    }

    /// <summary>
    /// Saves the row only if this relay still owns its claim (LockedUntil
    /// unchanged since the claim). False when another relay took it over: its
    /// result stands, this one is dropped. The message may then have been
    /// published twice, which the consumers' dedupe makes harmless.
    /// </summary>
    private async Task<bool> TrySaveOwnedAsync(OutboxMessage message, Activity? activity)
    {
        try
        {
            await _db.SaveChangesAsync(CancellationToken.None);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            _db.Entry(message).State = EntityState.Detached;
            activity?.SetTag(QuotesTelemetry.Tags.OutboxOutcome, "claim-lost");
            _logger.LogWarning(
                "Outbox message {MessageId} ({Type}): the claim expired and another publisher took the row over; " +
                "keeping its result, not this one (the consumers' dedupe absorbs a double publish)",
                message.Id, message.Type);
            return false;
        }
    }
}
