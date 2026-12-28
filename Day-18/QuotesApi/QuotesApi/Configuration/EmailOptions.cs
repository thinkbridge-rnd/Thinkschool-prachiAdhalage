using System.ComponentModel.DataAnnotations;

namespace QuotesApi.Configuration;

public enum EmailProvider
{
    /// <summary>Only logs that an email would be sent. Default: no Azure needed.</summary>
    Log,
    /// <summary>Azure Communication Services Email, signed in with Microsoft Entra (no key).</summary>
    Acs
}

public enum EmailCredential
{
    Default,
    AzureCli,
    ManagedIdentity
}

/// <summary>
/// Day 18: new-quote email notifications, bound from the "Email" section.
/// Only public values live here. Azure Communication Services is called with
/// a token from DefaultAzureCredential (your az login locally, the Container
/// App's Managed Identity in Azure), so there is no access key to store.
/// </summary>
public sealed record EmailOptions
{
    public const string SectionName = "Email";

    /// <summary>When false, no notification is queued and the worker does not run.</summary>
    public bool Enabled { get; init; } = true;

    public EmailProvider Provider { get; init; } = EmailProvider.Log;

    /// <summary>ACS endpoint, e.g. https://acs-quotes-day18.india.communication.azure.com.</summary>
    public string? Endpoint { get; init; }

    /// <summary>Sender address on a domain linked to the ACS resource (DoNotReply@....azurecomm.net).</summary>
    public string? SenderAddress { get; init; }

    public string SenderDisplayName { get; init; } = "Quotes App";

    /// <summary>
    /// How the app signs in to ACS: AzureCli (local dev, your az login),
    /// ManagedIdentity (Azure), or Default (DefaultAzureCredential, which tries
    /// several sources in turn and can be slow on a developer machine).
    /// </summary>
    public EmailCredential Credential { get; init; } = EmailCredential.Default;

    /// <summary>Entra tenant of the ACS resource (picks the right az login locally).</summary>
    public string? TenantId { get; init; }

    /// <summary>Client id of a user-assigned Managed Identity; empty for system-assigned.</summary>
    public string? ManagedIdentityClientId { get; init; }

    /// <summary>The worker checks the outbox at least this often, even with no signal.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "01:00:00")]
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(30);

    [Range(1, 20)]
    public int MaxAttempts { get; init; } = 5;

    /// <summary>Backoff before retry n is RetryBaseDelay * 2^(n-1).</summary>
    [Range(typeof(TimeSpan), "00:00:00", "01:00:00")]
    public TimeSpan RetryBaseDelay { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How long a claimed row stays locked before another worker may take it.</summary>
    [Range(typeof(TimeSpan), "00:00:10", "01:00:00")]
    public TimeSpan LockDuration { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Limit for one send; also bounds how long shutdown waits for it.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "00:05:00")]
    public TimeSpan SendTimeout { get; init; } = TimeSpan.FromSeconds(20);

    [Range(1, 100)]
    public int BatchSize { get; init; } = 10;

    /// <summary>Optional link to the app, shown in the email.</summary>
    public string? AppBaseUrl { get; init; }
}
