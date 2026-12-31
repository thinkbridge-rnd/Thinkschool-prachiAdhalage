using Azure.Messaging.ServiceBus;

namespace QuotesApi.Messaging;

/// <summary>
/// Messaging:Transport = ServiceBus. Publishes the outbox row to the topic.
///
/// MessageId = the outbox row's Guid, identical on every retry. The topic has
/// duplicate detection on (10-minute window): if we published, crashed before
/// marking the row Published, and publish it again, Service Bus drops the
/// second copy. Layer 1 of idempotency; the consumers' ProcessedMessages
/// table is layer 2 (redeliveries, and duplicates older than the window).
/// </summary>
public sealed class ServiceBusEventPublisher : IEventPublisher
{
    private readonly ServiceBusSender _sender;

    public ServiceBusEventPublisher(ServiceBusSender sender) => _sender = sender;

    public Task PublishAsync(OutboxMessage message, CancellationToken cancellationToken) =>
        _sender.SendMessageAsync(ToServiceBusMessage(message), cancellationToken);

    public static ServiceBusMessage ToServiceBusMessage(OutboxMessage message)
    {
        var sbMessage = new ServiceBusMessage(BinaryData.FromString(message.Payload))
        {
            MessageId = message.Id.ToString(),
            Subject = message.Type,
            ContentType = "application/json",
            CorrelationId = message.CorrelationId
        };
        sbMessage.ApplicationProperties["eventVersion"] = 1;
        return sbMessage;
    }
}
