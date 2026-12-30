using Azure.Core;
using Azure.Identity;

namespace QuotesApi.Configuration;

/// <summary>
/// How the app signs in to an Azure service (Communication Services email,
/// Service Bus) with Microsoft Entra instead of a key or connection string.
/// </summary>
public enum AzureCredentialKind
{
    /// <summary>DefaultAzureCredential: tries several sources in turn; can be slow on a developer machine.</summary>
    Default,
    /// <summary>Your `az login` (local development).</summary>
    AzureCli,
    /// <summary>The Container App's Managed Identity (Azure).</summary>
    ManagedIdentity
}

public static class AzureCredentialFactory
{
    public static TokenCredential Create(
        AzureCredentialKind kind,
        string? tenantId,
        string? managedIdentityClientId)
    {
        var tenant = string.IsNullOrWhiteSpace(tenantId) ? null : tenantId;
        var clientId = string.IsNullOrWhiteSpace(managedIdentityClientId) ? null : managedIdentityClientId;

        return kind switch
        {
            AzureCredentialKind.AzureCli => new AzureCliCredential(new AzureCliCredentialOptions { TenantId = tenant }),
            AzureCredentialKind.ManagedIdentity => clientId is null
                ? new ManagedIdentityCredential(ManagedIdentityId.SystemAssigned)
                : new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(clientId)),
            _ => new DefaultAzureCredential(new DefaultAzureCredentialOptions
            {
                TenantId = tenant,
                ManagedIdentityClientId = clientId
            })
        };
    }
}
