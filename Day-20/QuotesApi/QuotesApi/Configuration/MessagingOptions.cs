using System.ComponentModel.DataAnnotations;

namespace QuotesApi.Configuration;

public enum MessagingTransport
{
    /// <summary>
    /// No broker: the outbox publisher hands each event straight to the
    /// in-process handlers (email + audit). Default, and what the tests use.
    /// </summary>
    InMemory,

    /// <summary>Azure Service Bus topic with one subscription per consumer.</summary>
    ServiceBus
}

/// <summary>
/// Day 19: where QuoteCreated events go and how they are consumed.
/// Bound from the "Messaging" section. Only names here, no secret: the app
/// signs in to Service Bus with Microsoft Entra (az login locally).
/// </summary>
public sealed record MessagingOptions
{
    public const string SectionName = "Messaging";

    public MessagingTransport Transport { get; init; } = MessagingTransport.InMemory;

    /// <summary>Host name only, e.g. sb-quotes-day19.servicebus.windows.net.</summary>
    public string? FullyQualifiedNamespace { get; init; }

    [Required]
    public string TopicName { get; init; } = "quote-events";

    [Required]
    public string EmailSubscription { get; init; } = "email-notifications";

    [Required]
    public string AuditSubscription { get; init; } = "audit-log";

    public AzureCredentialKind Credential { get; init; } = AzureCredentialKind.Default;

    public string? TenantId { get; init; }

    public string? ManagedIdentityClientId { get; init; }

    /// <summary>
    /// When false this instance only publishes (no ServiceBusProcessor). Lets
    /// you run one publisher and several consumer instances.
    /// </summary>
    public bool EnableConsumers { get; init; } = true;

    /// <summary>Messages one instance handles in parallel, per subscription.</summary>
    [Range(1, 32)]
    public int MaxConcurrentCalls { get; init; } = 1;

    /// <summary>
    /// Must match the subscriptions' max-delivery-count in Azure (3). Only used
    /// to log "last attempt, Service Bus will dead-letter it".
    /// </summary>
    [Range(1, 2000)]
    public int MaxDeliveryCount { get; init; } = 3;

    /// <summary>The processor keeps renewing a message's lock for up to this long while a handler runs.</summary>
    [Range(typeof(TimeSpan), "00:00:10", "01:00:00")]
    public TimeSpan MaxAutoLockRenewalDuration { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Shown in logs and audit rows to prove competing consumers; default machine-pid.</summary>
    public string? InstanceName { get; init; }

    public string ResolveInstanceName() =>
        string.IsNullOrWhiteSpace(InstanceName)
            ? $"{Environment.MachineName}-{Environment.ProcessId}"
            : InstanceName;
}

/// <summary>
/// Day 19: the transactional outbox (was the Day 18 email outbox settings).
/// Bound from the "Outbox" section.
/// </summary>
public sealed record OutboxOptions
{
    public const string SectionName = "Outbox";

    /// <summary>When false, POST /api/quotes writes no event and the publisher does not run.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>The publisher checks the table at least this often, even with no signal.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "01:00:00")]
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(30);

    [Range(1, 20)]
    public int MaxAttempts { get; init; } = 5;

    /// <summary>Backoff before retry n is RetryBaseDelay * 2^(n-1).</summary>
    [Range(typeof(TimeSpan), "00:00:00", "01:00:00")]
    public TimeSpan RetryBaseDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long a claimed row stays locked before another publisher may take
    /// it. Keep it below the topic's duplicate-detection window (10 minutes),
    /// so a row re-published after a crash is still dropped as a duplicate.
    /// </summary>
    [Range(typeof(TimeSpan), "00:00:10", "01:00:00")]
    public TimeSpan LockDuration { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Limit for one publish (in-memory: one round of handlers).</summary>
    [Range(typeof(TimeSpan), "00:00:01", "00:05:00")]
    public TimeSpan PublishTimeout { get; init; } = TimeSpan.FromSeconds(30);

    [Range(1, 100)]
    public int BatchSize { get; init; } = 10;

    /// <summary>
    /// Day 20 live demo, Development only (refused at startup elsewhere):
    /// the relay kills the process right after the broker accepted a message
    /// and before the row is marked Published. Restart without it and the row
    /// is published again once LockDuration has passed.
    /// </summary>
    public bool SimulateCrashAfterPublish { get; init; }
}
