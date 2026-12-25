using System.ComponentModel.DataAnnotations;

namespace QuotesGateway;

/// <summary>
/// Settings bound from the "Gateway" section. Public values only: the gateway
/// authenticates to the Quotes API with its Managed Identity, which has no
/// secret to store.
/// </summary>
public sealed record GatewayOptions
{
    public const string SectionName = "Gateway";

    /// <summary>Base address of the Quotes API, e.g. https://quotes-api-day17.....azurecontainerapps.io</summary>
    [Required, Url]
    public string UpstreamAddress { get; init; } = string.Empty;

    /// <summary>Scope of the Quotes API app registration, e.g. api://&lt;app id&gt;/.default</summary>
    [Required]
    public string TokenScope { get; init; } = string.Empty;

    /// <summary>
    /// Client id of a user-assigned identity to use instead of the system-assigned
    /// one. Empty (the default) = the Container App's system-assigned identity.
    /// </summary>
    public string? ManagedIdentityClientId { get; init; }

    /// <summary>Browser origins allowed by CORS (the Static Web App, later the custom domain).</summary>
    public string[] AllowedOrigins { get; init; } = [];

    /// <summary>Header that carries the end user's token to the API (must match the API's ManagedIdentityCaller:UserTokenHeader).</summary>
    [Required]
    public string UserTokenHeader { get; init; } = "X-User-Authorization";

    /// <summary>How long one upstream request may take (the API scales to zero and its database auto-pauses).</summary>
    public TimeSpan UpstreamTimeout { get; init; } = TimeSpan.FromSeconds(150);
}
