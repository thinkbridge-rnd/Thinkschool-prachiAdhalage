namespace QuotesApi.Messaging;

/// <summary>
/// Day 20: a hook at the two moments where a crash of the relay matters, so a
/// test (or a live demo) can kill it there and prove that no message is lost.
///
///   claim (row = Processing, committed)
///     -> BeforePublish   crash here: nothing sent, row stays Processing
///     -> publish to the broker
///     -> AfterPublish    crash here: broker HAS the message, database still
///                        says Processing (the dangerous window)
///     -> mark Published (saved)
///
/// In both cases the claim's lock expires, the row is claimed again and
/// published again with the SAME MessageId. Nothing is lost (at least once);
/// the second copy is dropped by the topic's duplicate detection or skipped by
/// the consumers' ProcessedMessages check (idempotent consumer).
///
/// Whatever a hook throws is not treated as a publish failure: it escapes the
/// pass without saving anything, exactly like a process that died.
/// </summary>
public interface IOutboxFaultInjector
{
    void BeforePublish(OutboxMessage message);

    void AfterPublish(OutboxMessage message);
}

/// <summary>Production default: no faults.</summary>
public sealed class NoOutboxFaults : IOutboxFaultInjector
{
    public static readonly NoOutboxFaults Instance = new();

    public void BeforePublish(OutboxMessage message) { }

    public void AfterPublish(OutboxMessage message) { }
}

/// <summary>
/// Live demo only (Outbox:SimulateCrashAfterPublish = true, Development only):
/// kills the whole process right after the broker accepted the message and
/// before the row is marked Published. Environment.FailFast is a real crash:
/// no finally blocks, no graceful shutdown, no SaveChanges.
/// </summary>
public sealed class CrashAfterPublishFaultInjector : IOutboxFaultInjector
{
    private readonly ILogger<CrashAfterPublishFaultInjector> _logger;

    public CrashAfterPublishFaultInjector(ILogger<CrashAfterPublishFaultInjector> logger) => _logger = logger;

    public void BeforePublish(OutboxMessage message) { }

    public void AfterPublish(OutboxMessage message)
    {
        _logger.LogCritical(
            "SIMULATED CRASH: outbox message {MessageId} ({Type}) was accepted by the broker but is NOT marked Published. " +
            "Restart without Outbox:SimulateCrashAfterPublish; it is published again once its lock expires",
            message.Id, message.Type);

        Environment.FailFast($"Simulated outbox relay crash after publishing message {message.Id}, before marking it Published.");
    }
}
