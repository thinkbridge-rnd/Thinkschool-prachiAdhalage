using System.Diagnostics;
using Azure.Messaging.ServiceBus;
using QuotesApi.Configuration;
using QuotesApi.Diagnostics;

namespace QuotesApi.Messaging;

/// <summary>
/// Day 19: reads one topic subscription with a ServiceBusProcessor and hands
/// each message to THandler (resolved in a new DI scope per message).
///
/// Competing consumers: every API instance runs this worker on the same
/// subscription. Service Bus locks each message to one receiver, so the
/// instances share the work and each message is handled by one of them.
///
/// Settlement is explicit (AutoCompleteMessages = false):
///   Completed / Duplicate -> Complete   (removed from the subscription)
///   DeadLetter            -> DeadLetter (poison: to the DLQ now, with a reason)
///   Retry or exception    -> Abandon    (delivered again; after the
///                                        subscription's max delivery count (3)
///                                        Service Bus moves it to the DLQ itself,
///                                        reason MaxDeliveryCountExceeded)
///
/// Graceful shutdown: StopAsync calls StopProcessingAsync, which stops
/// receiving and waits for the handlers in progress; their messages are then
/// settled. A message that was never settled is unlocked when its lock
/// expires and delivered again (to this or another instance).
/// </summary>
public sealed class ServiceBusConsumerWorker<THandler> : BackgroundService
    where THandler : IMessageHandler
{
    /// <summary>Dev-only demo: a message with this application property set to true always fails.</summary>
    public const string SimulateFailureProperty = "simulateFailure";

    private readonly ServiceBusClient _client;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly MessagingOptions _options;
    private readonly string _subscription;
    private readonly string _consumerName;
    private readonly string _instance;
    private readonly bool _allowSimulatedFailures;
    private readonly ILogger _logger;
    private ServiceBusProcessor? _processor;

    public ServiceBusConsumerWorker(
        ServiceBusClient client,
        IServiceScopeFactory scopeFactory,
        MessagingOptions options,
        string subscription,
        string consumerName,
        bool allowSimulatedFailures,
        ILogger<ServiceBusConsumerWorker<THandler>> logger)
    {
        _client = client;
        _scopeFactory = scopeFactory;
        _options = options;
        _subscription = subscription;
        _consumerName = consumerName;
        _instance = options.ResolveInstanceName();
        _allowSimulatedFailures = allowSimulatedFailures;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _processor = _client.CreateProcessor(_options.TopicName, _subscription, new ServiceBusProcessorOptions
        {
            AutoCompleteMessages = false,
            MaxConcurrentCalls = _options.MaxConcurrentCalls,
            ReceiveMode = ServiceBusReceiveMode.PeekLock,
            PrefetchCount = 0, // competing consumers: don't hoard messages another instance could take
            MaxAutoLockRenewalDuration = _options.MaxAutoLockRenewalDuration
        });

        _processor.ProcessMessageAsync += ProcessMessageAsync;
        _processor.ProcessErrorAsync += OnErrorAsync;

        await _processor.StartProcessingAsync(stoppingToken);

        _logger.LogInformation(
            "[{Consumer}@{Instance}] listening on {Topic}/subscriptions/{Subscription} (max {MaxConcurrentCalls} at a time)",
            _consumerName, _instance, _options.TopicName, _subscription, _options.MaxConcurrentCalls);

        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown: StopAsync stops the processor.
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_processor is not null)
        {
            _logger.LogInformation(
                "[{Consumer}@{Instance}] stopping: no new messages, waiting for the ones in progress",
                _consumerName, _instance);

            await _processor.StopProcessingAsync(cancellationToken);
            await _processor.DisposeAsync();
            _processor = null;

            _logger.LogInformation("[{Consumer}@{Instance}] stopped", _consumerName, _instance);
        }

        await base.StopAsync(cancellationToken);
    }

    /// <summary>
    /// Handles and settles one message. The processor calls it; public so the
    /// settlement rules can be unit tested with a mocked receiver.
    /// </summary>
    public async Task ProcessMessageAsync(ProcessMessageEventArgs args)
    {
        var received = args.Message;
        var message = new InboundMessage(
            received.MessageId,
            received.Subject,
            received.Body,
            received.DeliveryCount,
            received.CorrelationId,
            received.EnqueuedTime);

        using var activity = QuotesTelemetry.ActivitySource.StartActivity(
            QuotesTelemetry.Spans.MessageHandle, ActivityKind.Consumer);
        activity?.SetTag(QuotesTelemetry.Tags.MessageId, message.MessageId);
        activity?.SetTag(QuotesTelemetry.Tags.MessageType, message.Subject);
        activity?.SetTag(QuotesTelemetry.Tags.Consumer, _consumerName);
        activity?.SetTag(QuotesTelemetry.Tags.DeliveryCount, message.DeliveryCount);

        using var scope = _logger.BeginScope(new Dictionary<string, object?>
        {
            ["MessageId"] = message.MessageId,
            ["Consumer"] = _consumerName,
            ["Instance"] = _instance,
            ["MessageCorrelationId"] = message.CorrelationId
        });

        HandleResult result;
        try
        {
            if (_allowSimulatedFailures &&
                received.ApplicationProperties.TryGetValue(SimulateFailureProperty, out var simulate) &&
                simulate is true)
            {
                throw new InvalidOperationException("Simulated failure (dev demo of MaxDeliveryCountExceeded)");
            }

            await using var handlerScope = _scopeFactory.CreateAsyncScope();
            var handler = handlerScope.ServiceProvider.GetRequiredService<THandler>();
            result = await handler.HandleAsync(message, args.CancellationToken);
        }
        catch (Exception ex)
        {
            QuotesTelemetry.RecordFailure(activity, ex);
            result = HandleResult.Retry($"{ex.GetType().Name}: {ex.Message}");
        }

        activity?.SetTag(QuotesTelemetry.Tags.MessageOutcome, result.Outcome.ToString());
        MessageOutcomeLog.Write(_logger, _consumerName, _instance, message, result);

        // Settle with CancellationToken.None: the handler's work is done, so
        // record the outcome even while the processor is stopping.
        switch (result.Outcome)
        {
            case MessageOutcome.Completed:
            case MessageOutcome.Duplicate:
                await args.CompleteMessageAsync(received, CancellationToken.None);
                break;

            case MessageOutcome.DeadLetter:
                await args.DeadLetterMessageAsync(
                    received, result.Reason, result.Description, CancellationToken.None);
                break;

            default:
                if (message.DeliveryCount >= _options.MaxDeliveryCount)
                    _logger.LogError(
                        "[{Consumer}@{Instance}] message {MessageId} failed on its last delivery ({DeliveryCount} of {MaxDeliveryCount}); Service Bus will move it to the dead-letter queue",
                        _consumerName, _instance, message.MessageId, message.DeliveryCount, _options.MaxDeliveryCount);

                await args.AbandonMessageAsync(received, cancellationToken: CancellationToken.None);
                break;
        }
    }

    private Task OnErrorAsync(ProcessErrorEventArgs args)
    {
        // Receive/settle errors (network, lock lost, missing role). The
        // processor keeps running and retries on its own.
        _logger.LogError(args.Exception,
            "[{Consumer}@{Instance}] Service Bus error in {ErrorSource} on {EntityPath}",
            _consumerName, _instance, args.ErrorSource, args.EntityPath);
        return Task.CompletedTask;
    }
}
