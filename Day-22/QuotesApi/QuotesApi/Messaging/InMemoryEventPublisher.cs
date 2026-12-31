namespace QuotesApi.Messaging;

/// <summary>
/// Messaging:Transport = InMemory (default, and the tests): no broker. Each
/// event goes straight to every handler (audit, then email), each in its own
/// DI scope, like two subscriptions would. A handler asking for Retry (or
/// throwing) makes the publish fail, so the outbox row is retried later; the
/// handlers that already succeeded see the same MessageId again and skip it
/// (Duplicate). There is no dead-letter queue in memory: a dead-letter result
/// is logged as an error and the row counts as published.
/// </summary>
public sealed class InMemoryEventPublisher : IEventPublisher
{
    // Audit first: it never calls an external service, so it is not held up
    // by an email failure.
    private static readonly Type[] HandlerTypes =
    [
        typeof(QuoteCreatedAuditHandler),
        typeof(QuoteCreatedEmailHandler)
    ];

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<InMemoryEventPublisher> _logger;

    public InMemoryEventPublisher(IServiceScopeFactory scopeFactory, ILogger<InMemoryEventPublisher> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    public async Task PublishAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        var inbound = new InboundMessage(
            message.Id.ToString(),
            message.Type,
            BinaryData.FromString(message.Payload),
            DeliveryCount: message.Attempts + 1,
            message.CorrelationId);

        var failures = new List<string>();

        foreach (var handlerType in HandlerTypes)
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            var handler = (IMessageHandler)scope.ServiceProvider.GetRequiredService(handlerType);

            HandleResult result;
            try
            {
                result = await handler.HandleAsync(inbound, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                result = HandleResult.Retry($"{ex.GetType().Name}: {ex.Message}");
            }

            MessageOutcomeLog.Write(_logger, handler.ConsumerName, "in-memory", inbound, result);

            if (result.Outcome == MessageOutcome.Retry)
                failures.Add($"{handler.ConsumerName}: {result.Description}");
        }

        if (failures.Count > 0)
            throw new InvalidOperationException(string.Join("; ", failures));
    }
}

/// <summary>One log line per handled message, the same for both transports.</summary>
internal static class MessageOutcomeLog
{
    public static void Write(ILogger logger, string consumer, string instance, InboundMessage message, HandleResult result)
    {
        switch (result.Outcome)
        {
            case MessageOutcome.DeadLetter:
                logger.LogError(
                    "[{Consumer}@{Instance}] message {MessageId} (delivery {DeliveryCount}) dead-lettered: {Reason} - {Description}",
                    consumer, instance, message.MessageId, message.DeliveryCount, result.Reason, result.Description);
                break;
            case MessageOutcome.Retry:
                logger.LogWarning(
                    "[{Consumer}@{Instance}] message {MessageId} (delivery {DeliveryCount}) failed, will be retried: {Description}",
                    consumer, instance, message.MessageId, message.DeliveryCount, result.Description);
                break;
            case MessageOutcome.Duplicate:
                logger.LogInformation(
                    "[{Consumer}@{Instance}] message {MessageId} (delivery {DeliveryCount}) is a duplicate: already processed, skipped",
                    consumer, instance, message.MessageId, message.DeliveryCount);
                break;
            default:
                logger.LogInformation(
                    "[{Consumer}@{Instance}] message {MessageId} (delivery {DeliveryCount}) completed: {Description}",
                    consumer, instance, message.MessageId, message.DeliveryCount, result.Description);
                break;
        }
    }
}
