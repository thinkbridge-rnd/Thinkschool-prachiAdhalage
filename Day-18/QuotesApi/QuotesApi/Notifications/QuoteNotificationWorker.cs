using Microsoft.Extensions.Options;
using QuotesApi.Configuration;

namespace QuotesApi.Notifications;

/// <summary>
/// Day 18: drains the quote notification outbox off the request thread.
///
/// Loop:
///   1. create a DI scope (fresh DbContext) and run one processor pass;
///   2. if the pass was full, go again at once (there may be more);
///   3. otherwise sleep until POST /api/quotes signals new work or
///      PollInterval passes (retries and rows missed by a lost signal).
///
/// Graceful shutdown (Ctrl+C, SIGTERM from Container Apps, a new revision):
///   - the host cancels stoppingToken; the wait in step 3 ends at once;
///   - a pass in progress claims no new row, but the email being sent is
///     allowed to finish and its result is saved (bounded by SendTimeout);
///   - the host waits up to HostOptions.ShutdownTimeout for ExecuteAsync to
///     return (set above SendTimeout in AddQuoteNotifications);
///   - rows not reached stay Pending (or Processing with an expiring lock) in
///     the database and are sent on the next start: nothing is lost.
/// </summary>
public sealed class QuoteNotificationWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly QuoteNotificationSignal _signal;
    private readonly EmailOptions _options;
    private readonly ILogger<QuoteNotificationWorker> _logger;

    public QuoteNotificationWorker(
        IServiceScopeFactory scopeFactory,
        QuoteNotificationSignal signal,
        IOptions<EmailOptions> options,
        ILogger<QuoteNotificationWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _signal = signal;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "Quote notification worker started (provider {Provider}, poll every {PollInterval})",
            _options.Provider, _options.PollInterval);

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var handled = await RunPassAsync(stoppingToken);

                if (handled >= _options.BatchSize)
                    continue;

                await WaitForWorkAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown while waiting or querying.
        }

        _logger.LogInformation("Quote notification worker stopped");
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Quote notification worker stopping: finishing the email in progress, if any");
        await base.StopAsync(cancellationToken);
    }

    private async Task<int> RunPassAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var processor = scope.ServiceProvider.GetRequiredService<QuoteNotificationProcessor>();
            return await processor.ProcessDueAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Database down, etc. Never let one bad pass kill the worker (an
            // unhandled exception would stop the host); try again after the wait.
            _logger.LogError(ex, "Quote notification pass failed; retrying after {PollInterval}", _options.PollInterval);
            return 0;
        }
    }

    private async Task WaitForWorkAsync(CancellationToken stoppingToken)
    {
        using var pollTimeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        pollTimeout.CancelAfter(_options.PollInterval);

        try
        {
            await _signal.WaitAsync(pollTimeout.Token);
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            // Poll interval elapsed with no signal: check the table anyway.
        }
    }
}
