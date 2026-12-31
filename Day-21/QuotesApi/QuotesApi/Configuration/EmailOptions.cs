using System.ComponentModel.DataAnnotations;

namespace QuotesApi.Configuration;

public enum EmailProvider
{
    /// <summary>Only logs that an email would be sent. Default: no Azure needed.</summary>
    Log,
    /// <summary>Azure Communication Services Email, signed in with Microsoft Entra (no key).</summary>
    Acs
}

/// <summary>
/// Day 18/19: the new-quote email, bound from the "Email" section.
/// Day 19: the email is sent by the "email-notifications" consumer of the
/// QuoteCreated event; the outbox and retry settings moved to OutboxOptions.
/// Only public values live here: ACS is called with a Microsoft Entra token,
/// so there is no access key to store.
/// </summary>
public sealed record EmailOptions
{
    public const string SectionName = "Email";

    /// <summary>When false, the email consumer completes QuoteCreated messages without sending.</summary>
    public bool Enabled { get; init; } = true;

    public EmailProvider Provider { get; init; } = EmailProvider.Log;

    /// <summary>ACS endpoint, e.g. https://acs-quotes-day18.india.communication.azure.com.</summary>
    public string? Endpoint { get; init; }

    /// <summary>Sender address on a domain linked to the ACS resource (DoNotReply@....azurecomm.net).</summary>
    public string? SenderAddress { get; init; }

    public string SenderDisplayName { get; init; } = "Quotes App";

    /// <summary>AzureCli locally (your az login), ManagedIdentity in Azure, or Default.</summary>
    public AzureCredentialKind Credential { get; init; } = AzureCredentialKind.Default;

    /// <summary>Entra tenant of the ACS resource (picks the right az login locally).</summary>
    public string? TenantId { get; init; }

    /// <summary>Client id of a user-assigned Managed Identity; empty for system-assigned.</summary>
    public string? ManagedIdentityClientId { get; init; }

    /// <summary>Limit for one send; also bounds how long shutdown waits for it.</summary>
    [Range(typeof(TimeSpan), "00:00:01", "00:05:00")]
    public TimeSpan SendTimeout { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>Optional link to the app, shown in the email.</summary>
    public string? AppBaseUrl { get; init; }
}
