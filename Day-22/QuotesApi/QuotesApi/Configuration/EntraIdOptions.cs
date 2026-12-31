using System.ComponentModel.DataAnnotations;

namespace QuotesApi.Configuration;

/// <summary>
/// Microsoft Entra ID settings, bound from the "EntraId" section. These are
/// public identifiers, not secrets: the API only validates Entra-issued tokens.
/// </summary>
public sealed record EntraIdOptions
{
    public const string SectionName = "EntraId";

    [Required]
    public string TenantId { get; init; } = string.Empty;

    [Required]
    public string ClientId { get; init; } = string.Empty;

    [Required]
    public string Audience { get; init; } = string.Empty;

    public string Authority => $"https://login.microsoftonline.com/{TenantId}/v2.0";
}
