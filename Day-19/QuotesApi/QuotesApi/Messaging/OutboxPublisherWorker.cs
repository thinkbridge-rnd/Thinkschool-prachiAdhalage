using Microsoft.Extensions.Options;
using QuotesApi.Configuration;

namespace QuotesApi.Messaging;

/// <summary>
/// Day 19 outbox publisher: the Day 18 BackgroundService loop, unchanged in
/// shape; only the work per row changed (publish an event instead of
/// sending an email).
///
/// Loop:
///   1. new DI scope (fresh DbContext), one OutboxProcessor pass;
///   2. full pass -> go again at once (there may be more);
///   3. otherwise sleep until POST /api/quotes signals or PollInterval passes.
///
/// Graceful shutdown: the wait ends at once; a pass in progress claims no new
/// row but lets the publish in progress finish and saves its result; rows
/// not reached stay Pending in the table and go out on the next start.
/// </summary>
public sealed class OutboxPublisherWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly OutboxSignal _signal;
    private readonly OutboxOptions _options;
    private readonly MessagingTransport _transport;
    private readonly ILogger<OutboxPublisherWorker> _logger;

    public OutboxPublisherWorker(
        IServiceScopeFactory scopeFactory,
        OutboxSignal signal,
        IOptions<OutboxOptions> options,
        IOptions<MessagingOptions> messaging,
        ILogger<OutboxPublisherWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _signal = signal;
        _options = options.Value;
        _transport = messaging.Value.Transport;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "Outbox publisher started (transport {Transport}, poll every {PollInterval})",
            _transport, _options.PollInterval);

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

        _logger.LogInformation("Outbox publisher stopped");
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Outbox publisher stopping: finishing the publish in progress, if any");
        await base.StopAsync(cancellationToken);
    }

    private async Task<int> RunPassAsync(CancellationToken stoppingToken)
    {
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var processor = scope.ServiceProvider.GetRequiredService<OutboxProcessor>();
            return await processor.ProcessDueAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Database down, etc. One bad pass must not stop the host.
            _logger.LogError(ex, "Outbox pass failed; retrying after {PollInterval}", _options.PollInterval);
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
