namespace QuotesApi.Messaging;

/// <summary>
/// Sends one outbox row to the broker. Throws when it was not accepted; the
/// outbox publisher then retries the row with backoff.
/// </summary>
public interface IEventPublisher
{
    Task PublishAsync(OutboxMessage message, CancellationToken cancellationToken);
}
