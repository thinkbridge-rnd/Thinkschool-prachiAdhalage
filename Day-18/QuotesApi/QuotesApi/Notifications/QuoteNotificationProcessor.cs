using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using QuotesApi.Common;
using QuotesApi.Configuration;
using QuotesApi.Data;
using QuotesApi.Diagnostics;

namespace QuotesApi.Notifications;

/// <summary>
/// One pass over the outbox: claim the rows that are due, send each, record
/// the result. Scoped: it uses the scoped DbContext, so the worker creates a
/// new scope (and DbContext) for every pass.
///
/// Claiming: a conditional UPDATE moves a row from Pending to Processing with
/// a lock time. Only one caller can win that UPDATE, so two API instances (or
/// two passes) never send the same row at the same time. A row left in
/// Processing by a crashed instance is taken again once its lock expires.
///
/// Delivery is at least once: if the process dies after the provider accepted
/// the email but before Sent is saved, the row is sent again after the lock
/// expires.
/// </summary>
public sealed class QuoteNotificationProcessor
{
    private readonly QuotesDbContext _db;
    private readonly IEmailSender _sender;
    private readonly QuoteNotificationEmailFactory _emailFactory;
    private readonly IClock _clock;
    private readonly EmailOptions _options;
    private readonly ILogger<QuoteNotificationProcessor> _logger;

    public QuoteNotificationProcessor(
        QuotesDbContext db,
        IEmailSender sender,
        QuoteNotificationEmailFactory emailFactory,
        IClock clock,
        IOptions<EmailOptions> options,
        ILogger<QuoteNotificationProcessor> logger)
    {
        _db = db;
        _sender = sender;
        _emailFactory = emailFactory;
        _clock = clock;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>
    /// Sends up to BatchSize due notifications and returns how many it handled.
    /// stoppingToken (host shutdown) stops it from claiming the next row; a
    /// send already in progress is not cancelled by it (see SendClaimedAsync).
    /// </summary>
    public async Task<int> ProcessDueAsync(CancellationToken stoppingToken)
    {
        var now = _clock.UtcNow.UtcDateTime;

        var dueIds = await _db.QuoteNotifications
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(n =>
                (n.Status == QuoteNotificationStatus.Pending && n.NextAttemptAt <= now) ||
                (n.Status == QuoteNotificationStatus.Processing && n.LockedUntil <= now))
            .OrderBy(n => n.Id)
            .Select(n => n.Id)
            .Take(_options.BatchSize)
            .ToListAsync(stoppingToken);

        var handled = 0;

        foreach (var id in dueIds)
        {
            // Graceful shutdown: finish the current row, never start a new one.
            if (stoppingToken.IsCancellationRequested)
                break;

            if (!await TryClaimAsync(id, stoppingToken))
                continue; // another worker took it

            await SendClaimedAsync(id);
            handled++;
        }

        return handled;
    }

    private async Task<bool> TryClaimAsync(int id, CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow.UtcDateTime;
        var lockedUntil = now + _options.LockDuration;

        var claimed = await _db.QuoteNotifications
            .IgnoreQueryFilters()
            .Where(n => n.Id == id &&
                ((n.Status == QuoteNotificationStatus.Pending && n.NextAttemptAt <= now) ||
                 (n.Status == QuoteNotificationStatus.Processing && n.LockedUntil <= now)))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(n => n.Status, QuoteNotificationStatus.Processing)
                .SetProperty(n => n.LockedUntil, lockedUntil),
                cancellationToken);

        return claimed == 1;
    }

    // Deliberately takes no stoppingToken. Once a row is claimed, the send runs
    // to completion (bounded by SendTimeout) and its result is saved, even if
    // shutdown starts meanwhile: cancelling half way would leave us not knowing
    // whether the email went out. HostOptions.ShutdownTimeout is set longer
    // than SendTimeout so the host waits for it.
    private async Task SendClaimedAsync(int id)
    {
        var notification = await _db.QuoteNotifications
            .IgnoreQueryFilters() // a quote soft-deleted after creation still gets its email
            .Include(n => n.Quote)
            .SingleAsync(n => n.Id == id);

        var attempt = notification.Attempts + 1;

        using var activity = QuotesTelemetry.ActivitySource.StartActivity(
            QuotesTelemetry.Spans.QuoteNotificationSend);
        activity?.SetTag(QuotesTelemetry.Tags.NotificationId, notification.Id);
        activity?.SetTag(QuotesTelemetry.Tags.QuoteId, notification.QuoteId);
        activity?.SetTag(QuotesTelemetry.Tags.NotificationAttempt, attempt);

        var started = Stopwatch.GetTimestamp();
        using var sendTimeout = new CancellationTokenSource(_options.SendTimeout);

        try
        {
            var email = _emailFactory.Create(notification, notification.Quote);

            var result = await _sender.SendAsync(email, sendTimeout.Token);

            notification.MarkSent(_clock.UtcNow, result.ProviderMessageId);
            await _db.SaveChangesAsync(CancellationToken.None);

            activity?.SetTag(QuotesTelemetry.Tags.NotificationOutcome, "sent");
            _logger.LogInformation(
                "Quote notification {NotificationId} for quote {QuoteId} sent to {Recipient} on attempt {Attempt} in {ElapsedMs} ms (provider id {ProviderMessageId})",
                notification.Id,
                notification.QuoteId,
                EmailAddressMask.Mask(notification.Recipient),
                attempt,
                (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                result.ProviderMessageId);
        }
        catch (Exception ex)
        {
            QuotesTelemetry.RecordFailure(activity, ex);

            var error = ex is OperationCanceledException && sendTimeout.IsCancellationRequested
                ? $"Timed out after {_options.SendTimeout} (sign-in to the provider or the send took too long)"
                : $"{ex.GetType().Name}: {ex.Message}";

            notification.RecordFailure(
                error,
                _clock.UtcNow,
                _options.MaxAttempts,
                _options.RetryBaseDelay);
            await _db.SaveChangesAsync(CancellationToken.None);

            if (notification.Status == QuoteNotificationStatus.Failed)
            {
                activity?.SetTag(QuotesTelemetry.Tags.NotificationOutcome, "failed");
                _logger.LogError(ex,
                    "Quote notification {NotificationId} for quote {QuoteId} failed on attempt {Attempt} ({Error}); giving up after {MaxAttempts} attempts",
                    notification.Id, notification.QuoteId, attempt, error, _options.MaxAttempts);
            }
            else
            {
                activity?.SetTag(QuotesTelemetry.Tags.NotificationOutcome, "retry");
                _logger.LogWarning(ex,
                    "Quote notification {NotificationId} for quote {QuoteId} failed on attempt {Attempt} ({Error}); retrying at {NextAttemptAt:o}",
                    notification.Id, notification.QuoteId, attempt, error, notification.NextAttemptAt);
            }
        }
    }
}
